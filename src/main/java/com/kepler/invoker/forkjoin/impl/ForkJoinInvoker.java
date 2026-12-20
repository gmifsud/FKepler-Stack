package com.kepler.invoker.forkjoin.impl;

import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ThreadPoolExecutor;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.util.Assert;

import com.kepler.KeplerRoutingException;
import com.kepler.KeplerValidateException;
import com.kepler.annotation.ForkJoin;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;
import com.kepler.host.Host;
import com.kepler.id.IDGenerators;
import com.kepler.invoker.Invoker;
import com.kepler.invoker.forkjoin.Forker;
import com.kepler.invoker.forkjoin.Joiner;
import com.kepler.mock.Mocker;
import com.kepler.mock.MockerContext;
import com.kepler.org.apache.commons.collections.map.MultiKeyMap;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestFactories;
import com.kepler.service.Imported;
import com.kepler.service.Quiet;
import com.kepler.service.Service;

/**
 * ForkJoin consumes only 1 Threshold permit; hard dependency on Headers.ENABLED
 * 
 * @author kim 2016-01-15
 */
public class ForkJoinInvoker implements Imported, Invoker {

	/**
	 * Set of Tags to fork the Request to
	 */
	public static final String TAGS_KEY = ForkJoinInvoker.class.getName().toLowerCase() + ".tags";

	private static final String TAGS_DEF = PropertiesUtils.get(ForkJoinInvoker.TAGS_KEY, Host.TAG_VAL);

	private static final boolean ACTIVED = PropertiesUtils.get(ForkJoinInvoker.class.getName().toLowerCase() + ".actived", false);

	private static final Log LOGGER = LogFactory.getLog(ForkJoinInvoker.class);

	volatile private MultiKeyMap forkers = new MultiKeyMap();

	private final ThreadPoolExecutor threads;

	private final RequestFactories request;

	private final IDGenerators generators;

	private final MockerContext mocker;

	private final Invoker delegate;

	private final Profile profile;

	private final Quiet quiet;

	private final Forks forks;

	private final Joins joins;

	public ForkJoinInvoker(Forks forks, Joins joins, Quiet quiet, Invoker delegate, Profile profile, IDGenerators generator, RequestFactories request, MockerContext mocker, ThreadPoolExecutor threads) {
		super();
		this.generators = generator;
		this.delegate = delegate;
		this.threads = threads;
		this.profile = profile;
		this.request = request;
		this.mocker = mocker;
		this.quiet = quiet;
		this.forks = forks;
		this.joins = joins;
	}

	@Override
	public boolean actived() {
		return ForkJoinInvoker.ACTIVED && Headers.ENABLED;
	}

	@Override
	public void subscribe(Service service) throws Exception {
		try {
			MultiKeyMap forkers = new MultiKeyMap();
			forkers.putAll(this.forkers);
			for (Method method : Service.clazz(service).getMethods()) {
				// Register Fork method
				ForkJoin forkjoin = method.getAnnotation(ForkJoin.class);
				if (forkjoin != null) {
					Assert.state(!method.getReturnType().equals(void.class), "Method must not return void ... ");
					forkers.put(service, method.getName(), forkjoin);
				}
			}
			this.forkers = forkers;
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			ForkJoinInvoker.LOGGER.info("Class not found: " + service);
		}
	}

	public void unsubscribe(Service service) throws Exception {
		try {
			MultiKeyMap forkers = new MultiKeyMap();
			forkers.putAll(this.forkers);
			for (Method method : Service.clazz(service).getMethods()) {
				forkers.removeMultiKey(service, method);
			}
			this.forkers = forkers;
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			ForkJoinInvoker.LOGGER.info("Class not found: " + service);
		}
	}

	@Override
	public Object invoke(Request request, Method method) throws Throwable {
		// Is Fork enabled? Otherwise pass to the next Invoker
		return this.forkers.containsKey(request.service(), request.method()) ? this.fork(request, method) : Invoker.EMPTY;
	}

	/**
	 * Mock
	 * 
	 * @param request
	 * @param exception
	 * @return
	 */
	private Object mock(Request request, KeplerRoutingException exception) throws Exception {
		Mocker mocker = this.mocker.get(request.service());
		if (mocker != null) {
			return mocker.mock(request);
		} else {
			throw exception;
		}
	}

	/**
	 * Get Forker strategy
	 * 
	 * @param name
	 * @param request
	 * @return
	 */
	private Forker fork(String name, Request request) {
		Forker forker = this.forks.get(name);
		if (forker == null) {
			throw new KeplerValidateException("None Forker for " + request);
		}
		return forker;
	}

	/**
	 * Get Joiner strategy
	 * 
	 * @param name
	 * @param request
	 * @return
	 */
	private Joiner join(String name, Request request) {
		Joiner joiner = this.joins.get(name);
		if (joiner == null) {
			throw new KeplerValidateException("None Joiner for " + request);
		}
		return joiner;
	}

	/**
	 * Get request tag group
	 * 
	 * @param request
	 * @return
	 */
	private String[] tag(Request request) {
		String tags = PropertiesUtils.profile(this.profile.profile(request.service()), ForkJoinInvoker.TAGS_KEY, ForkJoinInvoker.TAGS_DEF);
		return tags.split(";");
	}

	/**
	 * Dispatch request
	 * 
	 * @param request
	 * @return
	 */
	private Object fork(Request request, Method method) throws Throwable {
		try {
			ForkJoin fk = ForkJoin.class.cast(this.forkers.get(request.service(), request.method()));
			Joiner joiner = this.join(fk.join(), request);
			Forker forker = this.fork(fk.fork(), request);
			String[] tags = this.tag(request);
			// Send requests, wait for joined result
			return new ForkJoinProcessor(joiner).fork(request, method, forker, tags).value();
		} catch (KeplerRoutingException exception) {
			// On failure, try Mock
			return this.mock(request, exception);
		}
	}

	/**
	 * Fork/Join main flow
	 * 
	 * @author KimShen
	 *
	 */
	private class ForkJoinProcessor {

		/**
		 * Fork task list
		 */
		private final List<ForkerRunnable> forkers = new ArrayList<ForkerRunnable>();

		private final Joiner joiner;

		/**
		 * Exception (single)
		 */
		private Throwable throwable;

		/**
		 * Counter
		 */
		private int running;

		/**
		 * @param joiner
		 */
		private ForkJoinProcessor(Joiner joiner) {
			super();
			this.joiner = joiner;
		}

		/**
		 * Release resources
		 */
		private void release() {
			for (ForkerRunnable fork : this.forkers) {
				fork.release();
			}
		}

		/**
		 * Merge results
		 * 
		 * @return
		 */
		private Object join() {
			Object current = null;
			for (ForkerRunnable forker : this.forkers) {
				current = this.joiner.join(current, forker.response);
			}
			return current;
		}

		/**
		 * Check; throw if an exception occurred
		 * 
		 * @return
		 * @throws Throwable
		 */
		private ForkJoinProcessor valid() throws Throwable {
			if (this.throwable != null) {
				throw throwable;
			}
			return this;
		}

		public ForkJoinProcessor fork(Request request, Method method, Forker forker, String[] tags) {
			// Send request to every Tag cluster (may raise None Service Exception)
			for (int index = 0; index < tags.length; this.running++, index++) {
				// Split arguments
				Object[] args = forker.fork(request.args(), tags[index], this.running);
				// Generate ACK
				byte[] ack = ForkJoinInvoker.this.generators.get(request.service(), request.method()).generate();
				// Build request
				Request actual = ForkJoinInvoker.this.request.factory(request.serial()).request(request, ack, args).put(Host.TAG_KEY, tags[index]);
				ForkerRunnable runnable = new ForkerRunnable(this, actual, method);
				this.forkers.add(runnable);
				ForkJoinInvoker.this.threads.execute(runnable);
			}
			return this;
		}

		/**
		 * Decrement counter and trigger wake-up
		 */
		public void decrease() {
			synchronized (this) {
				// Wake up when counter reaches 0 or an exception occurred
				if ((--this.running) == 0 || this.throwable != null) {
					this.notifyAll();
				}
			}
		}

		// Exception callback
		public void throwable(Request request, Throwable throwable) {
			synchronized (this) {
				this.throwable = (this.throwable != null ? this.throwable : (ForkJoinInvoker.this.quiet.quiet(request, throwable.getClass()) ? null : throwable));
			}
		}

		public Object value() throws Throwable {
			try {
				// Synchronise on listener (ForkJoinProcessor)
				synchronized (this) {
					// Wait on listener until counter is 0, an exception occurs or interrupted
					while (this.running > 0 && this.throwable == null) {
						this.wait();
					}
				}
				return this.valid().join();
			} finally {
				// Release resources
				this.release();
			}
		}
	}

	private class ForkerRunnable implements Runnable {

		private final ForkJoinProcessor forker;

		private final Request request;

		private final Method method;

		/**
		 * Result
		 */
		volatile private Object response;

		/**
		 * Executing thread
		 */
		volatile private Thread thread;

		/**
		 * @param forker
		 * @param request
		 */
		private ForkerRunnable(ForkJoinProcessor forker, Request request, Method method) {
			super();
			this.request = request;
			this.method = method;
			this.forker = forker;
		}

		/**
		 * Try to interrupt the underlying incomplete AckFuture
		 * 
		 * @return
		 */
		public ForkerRunnable release() {
			if (this.thread != null) {
				this.thread.interrupt();
			}
			return this;
		}

		@Override
		public void run() {
			try {
				// Bind thread
				this.thread = Thread.currentThread();
				this.response = ForkJoinInvoker.this.delegate.invoke(this.request, this.method);
			} catch (Throwable e) {
				// Exception callback
				this.forker.throwable(this.request, e);
			} finally {
				// Unbind thread
				this.thread = null;
				// Decrement counter
				this.forker.decrease();
			}
		}
	}
}
