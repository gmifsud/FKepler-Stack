package com.kepler.protocol;

import java.io.Serializable;

import com.kepler.header.Headers;
import com.kepler.serial.SerialID;
import com.kepler.service.Service;

/**
 * SerialID, serialisation strategy
 * 
 * @author kim 2015-07-08
 */
public interface Request extends SerialID, Serializable {

	public Service service();

	public String method();
	
	public byte[] ack();

	/**
	 * Actual arguments
	 * 
	 * @return
	 */
	public Object[] args();

	/**
	 * Whether this is an async invocation
	 * 
	 * @return
	 */
	public boolean async();
	
	public Headers headers();
	
	/**
	 * Exact parameter types
	 * 
	 * @return
	 */
	public Class<?>[] types();

	/**
	 * Shortcut delegate
	 * 
	 * @param key
	 * @return
	 */
	public String get(String key);

	public String get(String key, String def);

	public Request put(String key, String value);

	public Request putIfAbsent(String key, String value);
	
	public Request put(String key, Object value);

	public Request putIfAbsent(String key, Object value);
}
