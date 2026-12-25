package com.kepler.invoker.async;

import com.kepler.thread.FutureDelegate;

/**
 * @author kim
 *
 * 2016-02-15
 */
class AsyncDelegate {

	/**
	 * Actual delegated Future
	 */
	private FutureDelegate delegate;

	private boolean blocking;

	/**
	 * @param delegate
	 * @param blocking whether the original call waits for the result
	 */
	AsyncDelegate(FutureDelegate delegate) {
		this.delegate = delegate;
	}

	/**
	 * Change blocking strategy
	 * 
	 * @param blocking
	 * @return
	 */
	AsyncDelegate blocking(boolean blocking) {
		this.blocking = blocking;
		return this;
	}

	/**
	 * Whether the original call waits for the result
	 * 
	 * @return
	 */
	boolean blocking() {
		return this.blocking;
	}

	FutureDelegate future() {
		return this.delegate;
	}
}
