package com.kepler.main;

/**
 * Called before startup
 *
 * @author kim 2015-09-15
 */
public interface Prepare {

	/**
	 * Read from System; Prepare does not depend on PropertiesUtils
	 */
	public static final String CLASS = System.getProperty(Prepare.class.getName().toLowerCase() + ".class", null);

	public void prepare() throws Exception;
}
