package com.kepler.protocol;

import java.lang.reflect.Method;

import com.kepler.header.Headers;
import com.kepler.serial.SerialID;
import com.kepler.service.Service;

/**
 * @author kim 2015-07-08
 */
public interface RequestFactory extends SerialID {

	/**
	 * @param headers
	 * @param service
	 * @param method
	 * @param async
	 * @param args
	 * @param types
	 * @param ack
	 * @param serial serialisation strategy
	 * @return
	 */
	public Request request(Headers headers, Service service, String method, boolean async, Object[] args, Class<?>[] types, byte[] ack, byte serial);

	public Request request(Headers headers, Service service, Method method, boolean async, Object[] args, byte[] ack, byte serial);

	/**
	 * Copy Request and replace Args
	 * 
	 * @param request
	 * @param args
	 * @return
	 */
	public Request request(Request request, byte[] ack, Object[] args);

	/**
	 * Copy Request and replace Async
	 * 
	 * @param request
	 * @param ack
	 * @return
	 */
	public Request request(Request request, byte[] ack, boolean async);

	/**
	 * Copy Request and replace Ack
	 * 
	 * @param request
	 * @param ack
	 * @return
	 */
	public Request request(Request request, byte[] ack);

}
