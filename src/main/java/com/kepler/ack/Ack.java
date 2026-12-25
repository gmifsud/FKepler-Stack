package com.kepler.ack;

import com.kepler.host.Host;
import com.kepler.protocol.Request;

/**
 * @author kim 2015-07-28
 */
public interface Ack {

	/**
	 * Initiator (local host)
	 * 
	 * @return
	 */
	public Host local();

	/**
	 * Target host
	 * 
	 * @return
	 */
	public Host remote();
	
	/**
	 * Elapsed time
	 * 
	 * @return
	 */
	public long elapse();

	/**
	 * Trace ID
	 * 
	 * @return
	 */
	public String trace();

	/**
	 * ACK status
	 * 
	 * @return
	 */
	public Status status();

	/**
	 * Original request
	 * 
	 * @return
	 */
	public Request request();
}
