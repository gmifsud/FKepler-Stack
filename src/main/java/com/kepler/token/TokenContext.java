package com.kepler.token;

import com.kepler.KeplerValidateException;
import com.kepler.channel.ChannelInvoker;
import com.kepler.protocol.Request;

/**
 * @author kim
 *
 * 2016-02-18
 */
public interface TokenContext {

	/**
	 * Whether active
	 * 
	 * @return
	 */
	public boolean actived();

	/**
	 * Append the Token
	 * 
	 * @param request
	 * @param invoker
	 * @return
	 */
	public Request set(Request request, ChannelInvoker invoker);

	/**
	 * Validate the Token
	 * 
	 * @param request
	 * @return
	 * @throws KeplerValidateException
	 */
	public Request valid(Request request) throws KeplerValidateException;
}
