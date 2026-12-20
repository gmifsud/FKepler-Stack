package com.kepler.header;

/**
 * @author kim 2015-07-14
 */
public interface HeadersContext {

	public Headers get();

	public Headers set(Headers headers);

	/**
	 * Remove the current Headers
	 * 
	 * @return
	 */
	public Headers release();
}
