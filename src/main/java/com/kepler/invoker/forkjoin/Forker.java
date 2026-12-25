package com.kepler.invoker.forkjoin;

/**
 * @author kim 2016-01-18
 */
public interface Forker {

	/**
	 * Split Args
	 * 
	 * @param args
	 * @param tag tag
	 * @param index 
	 * @return
	 */
	public Object[] fork(Object[] args, String tag, int index);

	public String name();
}
