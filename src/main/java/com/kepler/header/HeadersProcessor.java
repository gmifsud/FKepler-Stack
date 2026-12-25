package com.kepler.header;

import com.kepler.service.Service;

/**
 * @author kim 2015-07-14
 */
public interface HeadersProcessor {

	public Headers process(Service service, Headers headers);

	/**
	 * Sort order
	 * 
	 * @return
	 */
	public int sort();
}
