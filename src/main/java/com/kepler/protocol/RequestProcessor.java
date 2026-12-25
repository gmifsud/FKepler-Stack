package com.kepler.protocol;

/**
 * @author kim
 *
 * 2016-03-16
 */
public interface RequestProcessor {

	public Request process(Request request);

	/**
	 * Sort order
	 * 
	 * @return
	 */
	public int sort();
}
