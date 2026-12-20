package com.kepler.cache;

/**
 * Cache per Servce.method
 * 
 * @author KimShen
 *
 */
public interface Cache {

	/**
	 * Get the cached value
	 * 
	 * @return
	 */
	public Object get();

	/**
	 * Reset the cache
	 * 
	 * @param response cached content
	 * @return
	 */
	public Object set(Object response);

	/**
	 * Whether expired
	 * 
	 * @return
	 */
	public boolean expired();

	/**
	 * Invalidate the cache
	 * 
	 * @reurn whether the invalidation succeeded
	 * 
	 */
	public boolean invalid();
}
