package com.kepler.admin.transfer;

import java.io.Serializable;

import com.kepler.host.Host;

/**
 * 
 * @author kim 2015-07-24
 */
public interface Transfer extends Serializable {

	/**
	 * Reset counters
	 */
	public void reset();

	public Host local();

	public Host target();

	/**
	 * Round trip time
	 * 
	 * @return
	 */
	public long rtt();
	
	
	/**
	 * Maximum elapsed time
	 * 
	 * @return
	 */
	public long max();

	/**
	 * Total count
	 * 
	 * @return
	 */
	public long total();

	/**
	 * Timeout count
	 * 
	 * @return
	 */
	public long timeout();

	/**
	 * Exception count
	 * 
	 * @return
	 */
	public long exception();

	/**
	 * First collection time
	 * 
	 * @return
	 */
	public long timestamp();

	/**
	 * Whether active (needs collecting)
	 * 
	 * @return
	 */
	public boolean actived();
}
