package com.kepler.cache;

import com.kepler.service.Service;

/**
 * @author KimShen
 *
 */
public interface CacheExpired {

	/**
	 * Invalidate the given cache
	 * 
	 * @param service
	 * @param method
	 * @return
	 */
	public boolean expired(Service service, String method);
}
