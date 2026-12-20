package com.kepler.thread;

import java.io.Serializable;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerLocalException;

/**
 * Delegate Future. Warning: uses this as the monitor to avoid allocating unnecessary objects (by convention)
 * 
 * @author kim 2016-01-15
 */
public class FutureDelegate implements Serializable, Future<Object> {

	private static final Log LOGGER = LogFactory.getLog(FutureDelegate.class);

	private static final long serialVersionUID = 1L;

	volatile private Future<Object> actual;

	/**
	 * Throwable for release
	 */
	volatile private Throwable throwable;

	/**
	 * Whether bound
	 */
	volatile private boolean binding;

	/**
	 * Whether released
	 */
	volatile private boolean release;

	/**
	 * Exception check
	 * 
	 * @throws InterruptedException
	 * @throws ExecutionException
	 * @throws TimeoutException
	 */
	private FutureDelegate check4exception() {
		if (this.throwable != null) {
			// Throw directly if Runtime, otherwise wrap in KeplerLocalException
			if (RuntimeException.class.isAssignableFrom(this.throwable.getClass())) {
				throw RuntimeException.class.cast(this.throwable);
			}
			throw new KeplerLocalException(this.throwable);
		}
		return this;
	}

	/**
	 * Wait until bound or released
	 * 
	 * @throws InterruptedException
	 */
	private FutureDelegate waiting() throws InterruptedException {
		synchronized (this) {
			// Wait while neither bound nor released
			while (!this.binding && !this.release) {
				FutureDelegate.LOGGER.debug("Waiting future binding ... ");
				this.wait();
			}
		}
		return this;
	}

	public Future<Object> release(Throwable throwable) {
		synchronized (this) {
			// Mark as released
			this.release = true;
			// Record the exception
			this.throwable = throwable;
			this.notifyAll();
		}
		return this.actual;
	}

	public Future<Object> binding(Future<Object> future) {
		synchronized (this) {
			this.actual = future;
			// Mark as bound
			this.binding = true;
			this.notifyAll();
		}
		return this.actual;
	}

	@Override
	public boolean cancel(boolean interrupt) {
		return this.actual == null ? false : this.actual.cancel(interrupt);
	}

	@Override
	public boolean isCancelled() {
		return this.actual == null ? false : this.actual.isCancelled();
	}

	@Override
	public boolean isDone() {
		return this.actual == null ? false : this.actual.isDone();
	}

	@Override
	public Object get() throws InterruptedException, ExecutionException {
		try {
			return this.get(Integer.MAX_VALUE, TimeUnit.MILLISECONDS);
		} catch (TimeoutException e) {
			throw new ExecutionException(e);
		}
	}

	@Override
	public Object get(long timeout, TimeUnit unit) throws InterruptedException, ExecutionException, TimeoutException {
		// Waiting, and check for errors before calling the actual Future
		this.waiting().check4exception();
		return this.actual == null ? null : this.actual.get(timeout, unit);
	}
}
