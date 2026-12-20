package com.kepler.admin.transfer;

import java.util.Collection;

import com.kepler.ack.Ack;

/**
 * @author kim 2015-07-21
 */
public interface Collector {

	public void collect(Ack ack);

	public Transfer peek(Ack ack);

	public Collection<Transfers> transfers();
}
