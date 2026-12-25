package com.kepler.connection;

import com.kepler.host.Host;

/**
 * @author kim 2015-07-08
 */
public interface Connect {

	/**
	 * Establish a connection
	 * 
	 * @param host
	 * @throws Exception
	 */
	public void connect(Host host) throws Exception;
}
