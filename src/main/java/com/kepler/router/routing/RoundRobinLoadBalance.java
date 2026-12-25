package com.kepler.router.routing;

import java.util.concurrent.atomic.AtomicInteger;

import com.kepler.config.Profile;

/**
 * @author zhangjiehao 2015-09-07
 */
public class RoundRobinLoadBalance extends LoadBalance {

	public static final String NAME = "roundrobin";

	private final AtomicInteger indexes = new AtomicInteger(-1);

	public RoundRobinLoadBalance(Profile profile) {
		super(profile);
	}

	@Override
	public String name() {
		return RoundRobinLoadBalance.NAME;
	}

	@Override
	protected int next(int weights) {
		return (this.indexes.incrementAndGet() & Byte.MAX_VALUE) % weights;
	}
}
