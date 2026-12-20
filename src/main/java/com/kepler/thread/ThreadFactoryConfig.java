package com.kepler.thread;

import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

import com.kepler.annotation.Config;
import com.kepler.annotation.Internal;

/**
 * @author kim 2016-01-04
 * 
 * ThreadFactory has an implicit dependency chain ThreadFactory -> DefaultConnect -> DefaultImportedListener -> ZkContext -> ChainedExported -> ExportedDiscovery, so it cannot be loaded by DefaultConfig. Use this delegate class instead
 * 
 */
@Internal
public class ThreadFactoryConfig {

	public static final String MAX_KEY = "com.kepler.thread.threadfactory.max";

	public static final String CORE_KEY = "com.kepler.thread.threadfactory.core";

	public static final String KEEPALIVE_KEY = "com.kepler.thread.threadfactory.keepalive";

	private final ThreadPoolExecutor threads;

	public ThreadFactoryConfig(ThreadPoolExecutor threads) {
		super();
		this.threads = threads;
	}

	@Config(value = ThreadFactoryConfig.MAX_KEY)
	public void max(int size) {
		this.threads.setMaximumPoolSize(size);
	}

	@Config(value = ThreadFactoryConfig.CORE_KEY)
	public void core(int size) {
		this.threads.setCorePoolSize(size);
	}

	@Config(value = ThreadFactoryConfig.KEEPALIVE_KEY)
	public void keepalive(long keepalive) {
		this.threads.setKeepAliveTime(keepalive, TimeUnit.MILLISECONDS);
	}
}
