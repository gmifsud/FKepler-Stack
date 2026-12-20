package com.kepler.cache;

import com.kepler.service.Service;

/**
 * @author KimShen
 *
 */
public interface CacheContext {

	/**
	 * Get the cache
	 * 
	 * @param service
	 * @param method
	 * @return the current cache object; use expired to check whether it has expired
	 */
	public Cache get(Service service, String method);

	/**
	 * Update the cache
	 * 
	 * @param service
	 * @param method
	 * @param response value to cache
	 */
	public void set(Service service, String method, Object response);
}
