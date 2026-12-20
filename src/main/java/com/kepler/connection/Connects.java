package com.kepler.connection;

import com.kepler.host.Host;

/**
 * Connector (queue)
 * 
 * @author kim 2015-07-10
 */
public interface Connects {

	public Host get() throws Exception;

	public void put(Host host);
}
