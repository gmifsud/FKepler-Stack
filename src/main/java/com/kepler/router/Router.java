package com.kepler.router;

import java.util.Collection;

import com.kepler.host.Host;
import com.kepler.protocol.Request;

/**
 * @author kim 2015-07-08
 */
public interface Router {

	/**
	 * Get the host that will execute the given request
	 * 
	 * @param request
	 * @return
	 */
	public Host host(Request request);

	/**
	 * Get all hosts for the given request
	 * 
	 * @param request
	 * @return
	 */
	public Collection<Host> hosts(Request request);
}
