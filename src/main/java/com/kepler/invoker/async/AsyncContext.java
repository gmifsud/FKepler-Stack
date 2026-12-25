package com.kepler.invoker.async;

import java.util.concurrent.Future;

import com.kepler.KeplerValidateException;
import com.kepler.thread.FutureDelegate;

/**
 * @author kim
 *
 * 2016-02-15
 */
public class AsyncContext {

	private static final ThreadLocal<AsyncDelegate> DELEGATE = new ThreadLocal<AsyncDelegate>();

	/**
	 * Cascading activation check
	 */
	private static void valid() {
		if (!AsyncInvoker.ACTIVED) {
			throw new KeplerValidateException("Please setting the AsyncInvoker.actived when using AsyncContext ... ");
		}
	}

	/**
	 * Create and bind to the current context
	 * 
	 * @param blocking
	 * @return
	 */
	private static AsyncDelegate create(boolean blocking) {
		AsyncDelegate delegate = new AsyncDelegate(new FutureDelegate()).blocking(blocking);
		AsyncContext.DELEGATE.set(delegate);
		return delegate;
	}

	/**
	 * Bind async converter to the current context
	 * 
	 * @param blocking whether the original call waits for the result
	 * @return
	 */
	public static Future<Object> binding(boolean blocking) {
		AsyncContext.valid();
		// If already bound, update Blocking strategy and return; otherwise create
		AsyncDelegate delegate = AsyncContext.DELEGATE.get();
		return delegate != null ? delegate.blocking(blocking).future() : AsyncContext.create(blocking).future();
	}

	/**
	 * Get and release
	 * 
	 * @return
	 */
	static AsyncDelegate release() {
		AsyncDelegate delegate = AsyncContext.DELEGATE.get();
		AsyncContext.DELEGATE.set(null);
		AsyncContext.DELEGATE.remove();
		return delegate;
	}
}
