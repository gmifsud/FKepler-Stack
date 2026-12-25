package com.kepler.invoker.forkjoin.impl;

import com.kepler.invoker.forkjoin.Forker;

/**
 * Use identical Args
 * 
 * @author kim 2016-01-18
 */
public class Forker4Equals implements Forker {

	public static final String NAME = "equals";

	@Override
	public Object[] fork(Object[] args, String tag, int index) {
		return args;
	}

	@Override
	public String name() {
		return Forker4Equals.NAME;
	}
}
