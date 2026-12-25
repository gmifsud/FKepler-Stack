package com.kepler.admin.transfer;

import java.io.Serializable;
import java.util.Collection;

import com.kepler.ack.Status;
import com.kepler.host.Host;

/**
 * @author kim 2015-07-24
 */
public interface Transfers extends Serializable {

	public String service();

	public String version();

	public String method();

	/**
	 * Clear
	 */
	public void clear();

	/**
	 * Reset
	 */
	public void reset();

	public Collection<Transfer> transfers();

	public Transfer get(Host local, Host remote);

	public Transfer put(Host local, Host remote, Status status, long rtt);
}
