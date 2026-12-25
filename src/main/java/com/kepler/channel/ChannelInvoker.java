package com.kepler.channel;

import com.kepler.host.Host;
import com.kepler.invoker.Invoker;

/**
 * @author kim 2015-07-09
 */
public interface ChannelInvoker extends Invoker {

	/**
	 * Local host
	 * 
	 * @return
	 */
	public Host local();

	/**
	 * Remote host
	 * 
	 * @return
	 */
	public Host remote();

	/**
	 * Close channel
	 */
	public void close();

	/**
	 * Release resources (async)
	 */
	public void release();

	/**
	 * Release resources (immediately)
	 */
	public void releaseAtOnce();
}
