package com.kepler.ack;

import com.kepler.channel.ChannelInvoker;

/**
 * ACK timeout handling
 * 
 * @author kim
 *
 * 2016-02-09
 */
public interface AckTimeOut {

	/**
	 * @param invoker channel 
	 * @param ack
	 * @param times ACK (timeout) count in the current period
	 */
	public void timeout(ChannelInvoker invoker, Ack ack, long times);
}
