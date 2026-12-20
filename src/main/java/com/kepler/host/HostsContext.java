package com.kepler.host;

import java.util.Map;

import com.kepler.service.Service;

/**
 * @author kim 2015-07-09
 */
public interface HostsContext {

	/**
	 * Ban the given Host across all Hosts (all its services go offline)
	 * 
	 * @param host
	 */
	public void ban(Host host);

	/**
	 * Activate the given Host across all Hosts (all its services become available)
	 * 
	 * @param host
	 */
	public void active(Host host);

	/**
	 * Remove routing only; the connection is not closed
	 * 
	 * @param host
	 */
	public void remove(Host host, Service service);

	/**
	 * Get the Hosts for the given Service, creating them if absent
	 * 
	 * @param service
	 * @return
	 */
	public Hosts getOrCreate(Service service);

	/**
	 * Hosts 4 all service
	 * 
	 * @return
	 */
	public Map<Service, Hosts> hosts();
}
