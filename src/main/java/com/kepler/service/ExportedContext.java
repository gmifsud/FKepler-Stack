package com.kepler.service;

import com.kepler.invoker.Invoker;

/**
 * @author kim 2015-07-08
 */
public interface ExportedContext {

	/**
	 * Local invoker (proxy) for the service
	 * 
	 * @param service
	 * @return
	 */
	public Invoker get(Service service);
}
