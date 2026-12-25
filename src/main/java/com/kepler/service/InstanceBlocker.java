package com.kepler.service;

/**
 * Blocker
 * 
 * @author longyaokun
 *
 */
public interface InstanceBlocker {

	/**
	 * @param instance service instance
	 * 
	 * @return false means do not connect
	 */
	public boolean blocked(ServiceInstance instance);
}
