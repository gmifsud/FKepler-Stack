package com.kepler.config;

/**
 * Config parser (String to Object)
 * 
 * @author kim 2016-01-05
 */
public interface ConfigParser {

	/**
	 * Parse a String into the given type 
	 * @param request target type
	 * @param config
	 * @return
	 */
	public Object parse(Class<?> request, String config);

	/**
	 * Whether conversion to this Class is supported
	 * 
	 * @param request
	 * @return
	 */
	public boolean support(Class<?> request);
}
