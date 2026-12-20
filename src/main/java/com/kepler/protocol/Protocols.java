package com.kepler.protocol;

/**
 * @author KimShen
 *
 */
public interface Protocols {

	/**
	 * Get the Response/Request Class for the given serialisation protocol
	 * 
	 * @param serial
	 * @param protocol
	 * @return
	 */
	public Class<?> protocol(byte serial);
}
