package com.kepler.host;

import java.util.List;

/**
 * @author kim 2015-07-09
 */
public interface Hosts {

	public void wait(Host host);

	public void active(Host host);

	public void remove(Host host);

	public void replace(Host current, Host newone);

	public boolean ban(Host host);

	/**
	 * Whether the given host is contained
	 * 
	 * @param host
	 * @return
	 */
	public boolean contain(Host host);

	/**
	 * Get the default host list
	 * @return
	 */
	public List<Host> main();

	/**
	 * Get the hosts for the given tag
	 * @param tag
	 * @return
	 */
	public List<Host> tags(String tag);
	
	/**
	 * Get the hosts in the given state
	 * 
	 * @param state
	 * @return
	 */
	public List<Host> select(HostState state);

	/**
	 * Get the host at the given address
	 * 
	 * @param address
	 * @return
	 */
	public Host select(String sid);
}
