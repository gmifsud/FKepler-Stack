package com.kepler.protocol;

import com.kepler.serial.SerialID;

/**
 * @author kim 2015-07-08
 */
public interface ResponseFactory extends SerialID {

	/**
	 * @param ack
	 * @param response
	 * @param serial serialisation strategy
	 * @return
	 */
	public Response response(byte[] ack, Object response, byte serial);

	public Response throwable(byte[] ack, Throwable throwable, byte serial);

}
