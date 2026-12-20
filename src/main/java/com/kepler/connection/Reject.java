package com.kepler.connection;

import java.net.SocketAddress;

import com.kepler.KeplerValidateException;
import com.kepler.protocol.Request;

/**
 * @author kim
 *
 * 2016-03-09
 */
public interface Reject {

	/**
	 * Throw KeplerValidateException if the request is rejected
	 * 
	 * @param request
	 * @param address
	 * @return
	 * @throws KeplerValidateException
	 */
	public void reject(Request request, SocketAddress address) throws KeplerValidateException;

	public String name();
}
