package com.kepler.connection;

import java.util.concurrent.Delayed;

import com.kepler.host.Host;

/**
 * Host awaiting delayed reconnect
 * 
 * @author kim 2015-07-11
 */
public interface ConnectHost extends Delayed {

	public Host host();
}
