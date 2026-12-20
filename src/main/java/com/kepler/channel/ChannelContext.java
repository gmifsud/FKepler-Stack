package com.kepler.channel;

import com.kepler.host.Host;

/**
 * @author kim 2015-07-09
 */
public interface ChannelContext {

	/**
	 * Get the ChannelInvoker for the given Host
	 * 
	 * @param host
	 * @return
	 */
	public ChannelInvoker get(Host host);

	/**
	 * Remove the ChannelInvoker for the given Host
	 * 
	 * @param host
	 * @return
	 */
	public ChannelInvoker del(Host host);

	/**
	 * Register the ChannelInvoker for the given Host
	 * 
	 * @param host
	 * @param invoker
	 * @return
	 */
	public ChannelInvoker put(Host host, ChannelInvoker invoker);

	/**
	 * Whether a ChannelInvoker is registered for the given Host
	 * 
	 * @param host
	 * @return
	 */
	public boolean contain(Host host);
}
