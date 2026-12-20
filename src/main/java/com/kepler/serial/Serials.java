package com.kepler.serial;

/**
 * @author kim 2016-02-01
 */
public interface Serials {

	public SerialInput input(byte serial);

	public SerialOutput output(byte serial);

	/**
	 * Default Input
	 * 
	 * @return
	 */
	public SerialInput def4input();

	public SerialOutput def4output();

	/**
	 * Convert a name to its logical ID
	 * 
	 * @param name
	 * @return
	 */
	public byte input(String name);

	public byte output(String name);
}
