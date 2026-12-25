package com.kepler.config;

import java.util.Map;

/**
 * @author kim 2015-12-27
 */
public interface Config {

	/**
	 * Callback for new config
	 * 
	 * @param configs
	 */
	public void config(Map<String, String> configs);
}
