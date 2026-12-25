package com.kepler.invoker.async;

import java.util.concurrent.Future;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.config.PropertiesUtils;

/**
 * @author kim
 *
 * 2016-02-16
 */
abstract public class AsyncComponent {

	/**
	 * Whether to log errors (Warn) in the Future() thread
	 */
	private static final boolean WARNING = PropertiesUtils.get(AsyncComponent.class.getName().toLowerCase() + ".warning", false);

	private static final Log LOGGER = LogFactory.getLog(AsyncComponent.class);

	// Create thread Future, mark original method as non-blocking
	private final Future<Object> future = AsyncContext.binding(false);

	/**
	 * Delegate Cancel
	 * 
	 * @param interrupt
	 * @return
	 */
	public boolean cancel(boolean interrupt) {
		return this.future.cancel(interrupt);
	}

	public Future<Object> future() {
		try {
			// If not done (or timed out/failed) and not cancelled, call back to obtain the value
			if (!this.future.isDone() && !this.future.isCancelled()) {
				this.call();
			}
		} catch (Throwable throwable) {
			if (AsyncComponent.WARNING) {
				AsyncComponent.LOGGER.warn(throwable.getMessage(), throwable);
			}
		}
		return this.future;
	}

	abstract protected void call() throws Throwable;
}
