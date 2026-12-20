package com.kepler.transaction.impl;

import java.util.concurrent.BlockingQueue;
import java.util.concurrent.DelayQueue;
import java.util.concurrent.Delayed;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.context.ApplicationContext;
import org.springframework.context.ApplicationContextAware;

import com.kepler.config.PropertiesUtils;
import com.kepler.header.HeadersContext;
import com.kepler.header.impl.LazyHeaders;
import com.kepler.org.apache.commons.lang.reflect.MethodUtils;
import com.kepler.transaction.Guid;
import com.kepler.transaction.Invoker;
import com.kepler.transaction.Persistent;
import com.kepler.transaction.Request;
import com.kepler.transaction.Transaction;

/**
 * @author KimShen
 *
 */
public class DefaultTransaction implements Transaction, ApplicationContextAware {

	/**
	 * Rollback delay increment per retry
	 */
	private static final int INTERVAL_ADJUST = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".interval_adjust", 100);

	/**
	 * Cap on the rollback delay increment multiplier
	 */
	private static final int INTERVAL_MAX = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".interval_max", 10);

	/**
	 * Maximum rollback attempts
	 */
	private static final int DELAY_TIMES = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".delay_times", Integer.MAX_VALUE);

	/**
	 * Maximum rollback queue size
	 */
	private static final int DELAY_MAX = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".delay_max", Integer.MAX_VALUE);

	/**
	 * Rollback queue delay
	 */
	private static final int DELAY_INTERVAL = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".delay_interval", 500);

	/**
	 * Whether transaction rollback is enabled
	 */
	private static final boolean ACTIVED = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".actived", false);

	/**
	 * Number of rollback threads
	 */
	private static final int THREAD = PropertiesUtils.get(DefaultTransaction.class.getName().toLowerCase() + ".thread", 1);

	private static final Log LOGGER = LogFactory.getLog(DefaultTransaction.class);

	/**
	 * Built-in delay queue for rollback
	 */
	private final BlockingQueue<DelayRollback> queue = new DelayQueue<DelayRollback>();

	private final AtomicInteger threshold = new AtomicInteger();

	private final ThreadPoolExecutor executor;

	private final HeadersContext headers;

	/**
	 * Used to persist transaction requests
	 */
	private final Persistent persistent;

	private ApplicationContext context;

	volatile private boolean shutdown;

	public DefaultTransaction(ThreadPoolExecutor executor, HeadersContext headers, Persistent persistent) {
		super();
		this.persistent = persistent;
		this.executor = executor;
		this.headers = headers;
	}

	@Override
	public void setApplicationContext(ApplicationContext context) {
		this.context = context;
	}

	public void init() {
		if (DefaultTransaction.ACTIVED) {
			DefaultTransaction.LOGGER.info("Init rollback threads: " + DefaultTransaction.THREAD + " ... ");
			// For delayed processing
			for (int index = 0; index < DefaultTransaction.THREAD; index++) {
				this.executor.execute(new Rollback());
			}
			// For task recovery
			this.executor.execute(new Restore());
		}
	}

	public void destroy() {
		this.shutdown = true;
	}

	public Object commit(Request request, Invoker invoker) throws Exception {
		try {
			// Attach the Guid
			Guid.set(request.uuid());
			// Copy the Headers and persist the transaction
			this.persistent.persist(request.headers(new LazyHeaders(this.headers.get())));
			// Execute the transaction
			Object response = invoker.invoke(request.uuid(), request.args());
			// Release the transaction
			this.persistent.release(request.uuid());
			return response;
		} catch (Throwable e) {
			DefaultTransaction.LOGGER.error(e.getMessage(), e);
			// If rollback is enabled, roll back the transaction on failure
			if (DefaultTransaction.ACTIVED) {
				this.rollback(request);
			}
			throw e;
		} finally {
			// Release the Guid
			Guid.release();
		}
	}

	/**
	 * Add to the rollback task queue
	 * 
	 * @param request
	 */
	private void rollback(Request request) {
		try {
			// If the delay queue accepts this task
			if (this.allowed(request.uuid())) {
				// Push the failed transaction onto the delayed rollback queue
				this.queue.put(new DelayRollback(request));
			}
		} catch (Throwable e) {
			// If it cannot be pushed onto the delayed rollback queue, the persisted transaction is only read and rolled back on the next restart
			DefaultTransaction.LOGGER.error(e.getMessage(), e);
		}
	}

	/**
	 * Whether submission to the delayed rollback queue is allowed
	 * 
	 * @param uuid 
	 * @return
	 */
	private boolean allowed(String uuid) {
		boolean allowed = this.threshold.incrementAndGet() <= DefaultTransaction.DELAY_MAX;
		// Log if admission to the delay queue is refused
		if (!allowed) {
			// Revert the counter
			this.threshold.decrementAndGet();
			DefaultTransaction.LOGGER.warn("Delay queue not allowed this request: " + uuid + " ... ");
		}
		return allowed;
	}

	/**
	 * Delayed rollback task
	 * 
	 * @author KimShen
	 *
	 */
	private class DelayRollback implements Delayed {

		private final Request request;

		/**
		 * Current time + delay
		 */
		private long deadline;

		/**
		 * Retry count
		 */
		private int tries;

		private DelayRollback(Request request) {
			super();
			this.request = request;
			//Initialise
			this.prepare();
		}

		/**
		 * Prepare the delayed rollback task: reset the delay, increment the internal retry count and log it
		 * 
		 * @return
		 */
		public DelayRollback prepare() {
			// Compute the extra delay based on the retry count
			long extend = Math.min(this.tries, DefaultTransaction.INTERVAL_MAX) * DefaultTransaction.INTERVAL_ADJUST;
			DefaultTransaction.LOGGER.info("Rollback for " + this.request.location() + ", retry " + this.tries + " times and extend " + extend + " ms ... ");
			this.deadline = extend + TimeUnit.MILLISECONDS.convert(DefaultTransaction.DELAY_INTERVAL, TimeUnit.MILLISECONDS) + System.currentTimeMillis();
			this.tries++;
			return this;
		}

		public long getDelay(TimeUnit unit) {
			return unit.convert(this.deadline - System.currentTimeMillis(), TimeUnit.MILLISECONDS);
		}

		public int compareTo(Delayed o) {
			return this.getDelay(TimeUnit.SECONDS) >= o.getDelay(TimeUnit.SECONDS) ? 1 : -1;
		}

		/**
		 * Execute the rollback
		 * 
		 * @return True if the rollback succeeded
		 */
		public boolean rollback() {
			try {
				Guid.set(this.request.uuid());
				// Reset the Headers
				DefaultTransaction.this.headers.set(this.request.headers());
				Object service = DefaultTransaction.this.context.getBean(this.request.location().clazz());
				// If it is an Invoker, call the Invoker; otherwise call the specific Class
				if (Invoker.class.isAssignableFrom(service.getClass())) {
					Invoker.class.cast(service).invoke(this.request.uuid(), this.request.args());
				} else {
					MethodUtils.invokeMethod(service, this.request.location().method(), this.request.args());
				}
				// Success only if the rollback succeeds and the persisted file is deleted
				DefaultTransaction.this.persistent.release(this.request.uuid());
				return true;
			} catch (Throwable e) {
				// Rollback failed
				DefaultTransaction.LOGGER.error("UUID: " + this.request.uuid() + " message: " + e.getMessage(), e);
				return false;
			} finally {
				Guid.release();
				// Delete the Headers
				DefaultTransaction.this.headers.release();
			}
		}

		/**
		 * Get the UUID
		 * 
		 * @return
		 */
		public String uuid() {
			return this.request.uuid();
		}

		/**
		 * Whether to abort the rollback
		 * 
		 * @return
		 */
		public boolean terminate() {
			// Abort once the attempt count reaches the limit
			boolean terminate = this.tries >= DefaultTransaction.DELAY_TIMES;
			if (terminate) {
				DefaultTransaction.LOGGER.warn("Request: " + this.request.uuid() + " will be terminated ... ");
			}
			return terminate;
		}
	}

	/**
	 * Delayed rollback executor
	 * 
	 * @author KimShen
	 *
	 */
	private class Rollback implements Runnable {

		@Override
		public void run() {
			while (!DefaultTransaction.this.shutdown) {
				try {
					// If the delayed rollback task fails again, reset it and push it back onto the waiting queue
					DelayRollback rollback = DefaultTransaction.this.queue.take();
					// Decrement the threshold counter
					DefaultTransaction.this.threshold.decrementAndGet();
					// Try the rollback; if it fails and further attempts are allowed, check whether it may rejoin the delayed rollback queue, and if so requeue it
					if (!rollback.rollback() && !rollback.terminate() && DefaultTransaction.this.allowed(rollback.uuid())) {
						DefaultTransaction.this.queue.offer(rollback.prepare());
					}
				} catch (Throwable e) {
					DefaultTransaction.LOGGER.error(e.getMessage(), e);
				}
			}
			DefaultTransaction.LOGGER.warn(this.getClass() + " shutdown on thread (" + Thread.currentThread().getId() + ")");
		}
	}

	/**
	 * Task recovery executor
	 * 
	 * @author KimShen
	 *
	 */
	private class Restore implements Runnable {

		@Override
		public void run() {
			for (Request request : DefaultTransaction.this.persistent.list()) {
				try {
					DefaultTransaction.this.queue.put(new DelayRollback(request));
				} catch (Throwable e) {
					DefaultTransaction.LOGGER.error(e.getMessage(), e);
				}
			}
		}
	}
}
