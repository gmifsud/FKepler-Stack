package com.kepler.ack.impl;

import java.lang.reflect.Method;
import java.util.Arrays;
import java.util.concurrent.Executor;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerLocalException;
import com.kepler.KeplerRemoteException;
import com.kepler.KeplerTimeoutException;
import com.kepler.ack.Ack;
import com.kepler.ack.AckTimeOut;
import com.kepler.ack.Acks;
import com.kepler.ack.Status;
import com.kepler.admin.transfer.Collector;
import com.kepler.admin.transfer.Transfer;
import com.kepler.channel.ChannelInvoker;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.generic.reflect.analyse.Fields;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.header.impl.TraceContext;
import com.kepler.host.Host;
import com.kepler.mock.MockerResponse;
import com.kepler.protocol.Request;
import com.kepler.protocol.Response;
import com.kepler.service.Quiet;

/**
 * Warning: monitor uses this to avoid allocating unnecessary objects
 * 
 * @author kim 2015-07-23
 */
/**
 * @author KimShen
 *
 */
public class AckFuture implements Future<Object>, Runnable, Ack {

	/**
	 * Response correction (generic type conversion)
	 */
	private static final boolean CORRECT_ACTIVED = PropertiesUtils.get(AckFuture.class.getName().toLowerCase() + ".correct_actived", false);

	/**
	 * Whether the timeout is propagated
	 */
	public static final String TIMEOUT_PROPAGATE_KEY = AckFuture.class.getName().toLowerCase() + ".timeout_propagate";

	private static final boolean TIMEOUT_PROPAGATE_DEF = PropertiesUtils.get(AckFuture.TIMEOUT_PROPAGATE_KEY, false);

	public static final String TIMEOUT_KEY = AckFuture.class.getName().toLowerCase() + ".timeout";

	/**
	 * Default maximum timeout
	 */
	private static final int TIMEOUT_DEF = PropertiesUtils.get(AckFuture.TIMEOUT_KEY, 60000);

	private static final Log LOGGER = LogFactory.getLog(AckFuture.class);

	/**
	 * ACK creation time
	 */
	private final long start = System.currentTimeMillis();

	/**
	 * Thread holding the ACK
	 */
	private final Thread thread = Thread.currentThread();

	/**
	 * Trace
	 */
	private final String trace = TraceContext.getTrace();

	/**
	 * Generic type analysis
	 */
	private final FieldsAnalyser analyser;

	/**
	 * Executing channel
	 */
	private final ChannelInvoker invoker;

	/**
	 * Info collection
	 */
	private final Collector collector;

	/**
	 * Timeout handling
	 */
	private final AckTimeOut timeout;

	/**
	 * EventLoop
	 */
	private final Executor executor;

	/**
	 * Original request
	 */
	private final Request request;

	/**
	 * Original method (may be Null)
	 */
	private final Method method;

	/**
	 * Timeout limit
	 */
	private final long deadline;

	/**
	 * Quiet check
	 */
	private final Quiet quiet;

	/**
	 * ACK status, default WAITING
	 */
	volatile private Status stauts = Status.WAITING;

	/**
	 * Whether interrupted
	 */
	volatile private boolean interrupt;

	/**
	 * Service response (Callback)
	 */
	volatile private Response response;

	/**
	 * Service response time
	 */
	volatile private long receive;

	/**
	 * Ack collection
	 */
	volatile private Acks acks;

	public AckFuture(FieldsAnalyser analyser, ChannelInvoker invoker, AckTimeOut timeout, Collector collector, Executor executor, Method method, Request request, Profile profile, Quiet quiet) {
		super();
		this.quiet = quiet;
		this.method = method;
		this.invoker = invoker;
		this.timeout = timeout;
		this.request = request;
		this.executor = executor;
		this.analyser = analyser;
		this.collector = collector;
		// Compute final Timeout
		this.deadline = this.deadline(profile, request);
	}

	/**
	 * Compute Timeout
	 * 
	 * @param deadline
	 * @return
	 */
	private long deadline(Profile profile, Request request) {
		long deadline_config = PropertiesUtils.profile(profile.profile(request.service()), AckFuture.TIMEOUT_KEY, AckFuture.TIMEOUT_DEF);
		// If timeout <= 0, treat as no timeout
		long deadline_actual = deadline_config > 0 ? deadline_config : Long.MAX_VALUE;
		// If Timeout propagation is enabled, put it in a Header for the server to check
		if (PropertiesUtils.profile(profile.profile(request.service()), AckFuture.TIMEOUT_PROPAGATE_KEY, AckFuture.TIMEOUT_PROPAGATE_DEF)) {
			request.put(AckFuture.TIMEOUT_PROPAGATE_KEY, System.currentTimeMillis() + deadline_actual);
		}
		return deadline_actual;
	}

	/**
	 * Bind
	 * 
	 * @param acks
	 * @return
	 */
	public AckFuture acks(Acks acks) {
		this.acks = acks;
		return this;
	}

	/**
	 * Process log message
	 * 
	 * @return
	 */
	private String message4request(String reason) {
		return "Ack (" + Arrays.toString(this.request.ack()) + ") for " + this.request.service() + "[method=" + this.request.method() + "] to " + this.invoker.remote().address() + " " + reason + " after: " + (System.currentTimeMillis() - this.start);
	}

	/**
	 * Whether interrupted
	 * 
	 * @return
	 * @throws KeplerLocalException
	 */
	private AckFuture checkInterrupt() throws InterruptedException {
		if (this.interrupt) {
			throw new InterruptedException(this.message4request("interrupt"));
		}
		return this;
	}

	/**
	 * Whether cancelled
	 * 
	 * @return
	 * @throws KeplerLocalException
	 */
	private AckFuture checkCancel() throws KeplerLocalException {
		if (Status.CANCEL.equals(this.stauts)) {
			throw new KeplerLocalException(this.message4request("cancel"));
		}
		return this;
	}

	/**
	 * Whether timed out
	 * 
	 * @return
	 */
	private AckFuture checkTimeout() throws KeplerLocalException {
		if (Status.TIMEOUT.equals(this.stauts)) {
			throw new KeplerTimeoutException(this.message4request("timeout"));
		}
		return this;
	}

	/**
	 * Whether an exception occurred
	 * 
	 * @return
	 */
	private AckFuture checkException() throws KeplerRemoteException {
		if (!this.response.valid()) {
			// If quiet, keep Done status
			this.stauts = this.quiet.quiet(this.request, this.method, this.response.throwable().getClass()) ? Status.DONE : Status.EXCEPTION;
			// Wrap anything that is not a KeplerRemoteException
			throw KeplerRemoteException.class.isAssignableFrom(this.response.throwable().getClass()) ? KeplerRemoteException.class.cast(this.response.throwable()) : new KeplerRemoteException(this.response.throwable());
		}
		return this;
	}

	public Host local() {
		return this.invoker.local();
	}

	public Host remote() {
		return this.invoker.remote();
	}

	public Status status() {
		return this.stauts;
	}

	public Request request() {
		return this.request;
	}

	/**
	 * Response callback
	 * 
	 * @param
	 */
	public void response(Response response) {
		synchronized (this) {
			this.receive = System.currentTimeMillis();
			// If status is waiting, keep the response and wake up (a late or duplicate response must not replace an unread one)
			if (this.stauts == Status.WAITING) {
				this.response = response;
				this.stauts = Status.DONE;
				this.notifyAll();
			}
		}
	}

	public boolean cancel(boolean interrupt) {
		// Guard case1, return immediately if done
		if (this.isDone()) {
			return false;
		}
		// Guard case2, return immediately if cancelled
		if (this.isCancelled()) {
			return true;
		}
		synchronized (this) {
			// Guard case1, synchronised check
			if (this.isDone()) {
				return false;
			}
			// Guard case2, synchronised check
			if (this.isCancelled()) {
				return true;
			}
			// Switch status
			this.stauts = Status.CANCEL;
			// Mark whether to interrupt
			this.interrupt = interrupt;
			if (this.interrupt) {
				this.thread.interrupt();
			} else {
				this.notifyAll();
			}
			return true;
		}
	}

	@Override
	public boolean isCancelled() {
		return Status.CANCEL.equals(this.stauts);
	}

	@Override
	public boolean isDone() {
		// Done, timeout or exception all count as Done
		return Status.DONE.equals(this.stauts) || Status.TIMEOUT.equals(this.stauts) || Status.EXCEPTION.equals(this.stauts);
	}

	@Override
	public Object get() throws InterruptedException {
		// Use default timeout
		return this.get(this.deadline, TimeUnit.MILLISECONDS);
	}

	@Override
	public Object get(long timeout, TimeUnit unit) throws InterruptedException {
		try {
			// Take the minimum Timeout, at least 1 ms (Object.wait(0) would wait without limit)
			this.waiting(Math.max(1, Math.min(unit.toMillis(timeout), this.deadline)));
			Object response_source = this.response();
			// Guard case1, no correction needed
			if (!AckFuture.CORRECT_ACTIVED) {
				return response_source;
			}
			if (response_source == null) {
				return response_source;
			}

			// Get actual response
			Object response_actual = MockerResponse.class.isAssignableFrom(response_source.getClass()) ? MockerResponse.class.cast(response_source).response() : response_source;
			// Guard case2, null response
			if (response_actual == null) {
				return response_actual;
			}
			try {
				Fields[] fields = this.analyser.get(this.method);
				// Guard case4, cannot convert
				if (fields == null || fields.length == 0) {
					AckFuture.LOGGER.warn("[generic-failed][service=" + this.request.service() + "][method=" + this.method + "]");
					return response_actual;
				}
				return fields[0].actual(response_actual);
			} catch (Throwable e) {
				// Convert; on failure return the original type
				AckFuture.LOGGER.error(e.getMessage(), e);
				return response_source;
			}
		} finally {
			this.completed();
		}
	}

	/**
	 * Follow-up work
	 */
	private void completed() {
		// Remove ACK
		this.executor.execute(this);
		// Collect info
		this.collector.collect(this);
		// Timeout handling
		if (this.stauts.equals(Status.TIMEOUT)) {
			// Timed out on first access: Transfer = null
			Transfer transfer = this.collector.peek(this);
			this.timeout.timeout(this.invoker, this, transfer != null ? transfer.timeout() : 1);
		}
	}

	/**
	 * Mark status as timed out if elapsed time exceeds the given timeout
	 * 
	 * @param timeout
	 * @return
	 */
	private void timeout(long timeout) {
		// Only a waiting ACK can time out: a response stored meanwhile completes it
		if (this.stauts == Status.WAITING && (System.currentTimeMillis() - this.start) > timeout) {
			this.stauts = Status.TIMEOUT;
		}
	}

	private void waiting(long timeout) throws InterruptedException {
		synchronized (this) {
			// Block while: not done and not cancelled
			while (!this.isDone() && !this.isCancelled()) {
				try {
					this.wait(timeout);
				} finally {
					// Check whether timed out
					this.timeout(timeout);
				}
			}
		}
	}

	private Object response() throws InterruptedException {
		// Check interrupted, timed out, cancelled, exception thrown
		return this.checkInterrupt().checkTimeout().checkCancel().checkException().response.response();
	}

	public String trace() {
		return this.trace;
	}

	/**
	 * Elapsed time
	 * 
	 * @return
	 */
	public long elapse() {
		return this.receive - this.start;
	}

	@Override
	public void run() {
		// Remove ACK
		this.acks.remove(this.request.ack());
	}
}