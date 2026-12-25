package com.kepler.invoker.async;

import java.util.concurrent.Executor;
import java.util.concurrent.Future;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/**
 * @author kim
 *
 * 2016-02-16
 */
public class AsyncPromise {

	private final ThreadPoolExecutor threads;

	public AsyncPromise(ThreadPoolExecutor threads) {
		super();
		this.threads = threads;
	}

	@SafeVarargs
	final public void promise(AsyncCallback callback, Future<Object>... futures) {
		this.threads.execute(new FutureLaunch(callback, futures));
	}

	@SafeVarargs
	final public void promise(int timeout, AsyncCallback callback, Future<Object>... futures) {
		this.threads.execute(new FutureLaunch(timeout, callback, futures));
	}

	@SafeVarargs
	final public static void promise(AsyncCallback callback, Executor executor, Future<Object>... futures) {
		executor.execute(new FutureLaunch(callback, futures));
	}

	@SafeVarargs
	final public static void promise(int timeout, AsyncCallback callback, Executor executor, Future<Object>... futures) {
		executor.execute(new FutureLaunch(timeout, callback, futures));
	}

	/**
	 * 
	 * @author kim
	 *
	 * 2016-02-16
	 */
	private static class FutureLaunch implements Runnable {

		/**
		 * Pending Futures
		 */
		private final Future<Object>[] futures;

		private final AsyncCallback callback;

		/**
		 * Actual Future results
		 */
		private final Object[] args;

		private final int timeout;

		@SafeVarargs
		private FutureLaunch(AsyncCallback callback, Future<Object>... futures) {
			this(Integer.MAX_VALUE, callback, futures);
		}

		@SafeVarargs
		private FutureLaunch(int timeout, AsyncCallback callback, Future<Object>... futures) {
			this.args = new Object[futures.length];
			this.callback = callback;
			this.timeout = timeout;
			this.futures = futures;
		}

		public void run() {
			try {
				// Prepare data, then call back
				this.callback.callback(this.get4args(this.args, this.timeout));
			} catch (Throwable throwable) {
				// Exception handling
				this.callback.throwable(throwable);
			} finally {
				this.release();
			}
		}

		private void release() {
			// Try to cancel remaining tasks
			for (Future<Object> each : this.futures) {
				each.cancel(true);
			}
		}

		private Object[] get4args(Object[] args, int timeout) throws Throwable {
			// Prepare Future data
			for (int index = 0; index < args.length; index++) {
				args[index] = this.futures[index].get(timeout, TimeUnit.MILLISECONDS);
			}
			return args;
		}
	}
}
