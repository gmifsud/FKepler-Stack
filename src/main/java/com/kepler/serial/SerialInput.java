package com.kepler.serial;

import java.io.InputStream;

import com.kepler.KeplerSerialException;

/**
 * @author kim 2015-07-08
 */
public interface SerialInput extends SerialID, SerialName {

	public <T> T input(byte[] data, Class<T> clazz) throws KeplerSerialException;

	/**
	 * @param clazz
	 * @param input
	 * @param buffer suggested buffer size
	 * @return
	 * @throws Exception
	 */
	public <T> T input(InputStream input, int buffer, Class<T> clazz) throws KeplerSerialException;
}
