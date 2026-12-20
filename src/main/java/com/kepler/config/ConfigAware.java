package com.kepler.config;

import java.util.Map;

/**
 * Config update
 * 
 * @author zhangjiehao 2015-12-30
 */
public interface ConfigAware {

	/**
	 * @param current current config
	 * @param newconfig new config
	 */
	public void changed(Map<String, String> current, Map<String, String> newconfig);

}
