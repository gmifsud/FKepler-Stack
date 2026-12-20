package com.kepler.generic.reflect.convert;

/**
 * Value getter
 * 
 * @author KimShen
 *
 */
public interface Getter {

	/**
	 * Whether it is empty
	 * 
	 * @return
	 */
	public boolean empty();

	/**
	 * Next value
	 * 
	 * @return
	 */
	public Object next();

	/**
	 * Total length
	 * 
	 * @return
	 */
	public int length();
}