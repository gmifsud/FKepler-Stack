package com.kepler.protocol;

import java.io.Serializable;

import com.kepler.serial.SerialID;
import com.kepler.serial.SerialResend;

/**
 * SerialID, serialisation strategy
 * 
 * @author kim 2015-07-08
 */
public interface Response extends SerialID, SerialResend, Serializable {

	public byte[] ack();

	/**
	 * Whether an Exception is present
	 * 
	 * @return
	 */
	public boolean valid();

	public Object response();

	public Throwable throwable();
}
