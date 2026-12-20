package com.kepler.invoker.forkjoin;

/**
 * @author kim 2016-01-16
 */
public interface Joiner {

	/**
	 * @param current current value
	 * @param joined value to join
	 * @return
	 */
	public Object join(Object current, Object joined);

	public String name();
}
