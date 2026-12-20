package com.kepler.extension;

/**
 * @author kim 2015-07-14
 */
public interface Extension {

	/**
	 * Install extension point
	 * 
	 * @param instance
	 * @return
	 */
	public Extension install(Object instance);

	public Class<?> interested();
}
