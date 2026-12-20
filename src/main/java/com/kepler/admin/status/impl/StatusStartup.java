package com.kepler.admin.status.impl;

import java.io.File;
import java.lang.management.GarbageCollectorMXBean;
import java.lang.management.ManagementFactory;
import java.lang.management.MemoryMXBean;
import java.lang.management.MemoryUsage;
import java.lang.management.OperatingSystemMXBean;
import java.lang.management.RuntimeMXBean;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import com.kepler.admin.status.Status;
import com.kepler.config.PropertiesUtils;

/**
 * Collects startup information
 * 
 * @author kim 2016-01-02
 */
public class StatusStartup implements Status {

	private final Map<String, Object> status = new HashMap<String, Object>();

	public StatusStartup() {
		this.init();
	}

	private void init() {
		this.init4gc();
		this.init4app();
		this.init4env();
		this.init4memory();
		this.init4system();
		this.init4kepler();
	}

	/**
	 * Collect GC policy
	 */
	private void init4gc() {
		List<GarbageCollectorMXBean> collectors = ManagementFactory.getGarbageCollectorMXBeans();
		List<String> names = new ArrayList<String>();
		for (GarbageCollectorMXBean each : collectors) {
			names.add(each.getName());
		}
		this.status.put("gc_names", names);
	}

	/**
	 * Collect application information
	 */
	private void init4app() {
		// Startup path
		this.status.put("app_path", new File("").getAbsolutePath());
		// Startup time
		this.status.put("app_uptime", ManagementFactory.getRuntimeMXBean().getUptime());
		// Startup arguments
		this.status.put("app_arguments", ManagementFactory.getRuntimeMXBean().getInputArguments().toString());
	}

	/**
	 * Collect environment information
	 */
	private void init4env() {
		RuntimeMXBean runtime = ManagementFactory.getRuntimeMXBean();
		this.status.put("env_name", runtime.getName());
		this.status.put("env_vm_name", runtime.getVmName());
		this.status.put("env_vm_version", runtime.getVmVersion());
		this.status.put("env_spec_vendor", runtime.getSpecVendor());
		this.status.put("env_spec_version", runtime.getSpecVersion());
	}

	/**
	 * Collect memory information
	 */
	private void init4memory() {
		MemoryMXBean memory = ManagementFactory.getMemoryMXBean();
		MemoryUsage usage4heap = memory.getHeapMemoryUsage();
		MemoryUsage usage4nonheap = memory.getNonHeapMemoryUsage();
		this.status.put("memory_heap_init", usage4heap.getInit());
		this.status.put("memory_heap_commited", usage4heap.getCommitted());
		this.status.put("memory_nonheap_init", usage4nonheap.getInit());
		this.status.put("memory_nonheap_commited", usage4nonheap.getCommitted());
	}

	/**
	 * Collect system information
	 */
	private void init4system() {
		OperatingSystemMXBean system = ManagementFactory.getOperatingSystemMXBean();
		this.status.put("system_arch", system.getArch());
		this.status.put("system_name", system.getName());
		this.status.put("system_version", system.getVersion());
		this.status.put("system_processors", system.getAvailableProcessors());
	}

	/**
	 * Collect framework information
	 */
	private void init4kepler() {
		// Standard config path
		this.status.put("kepler_path_config", PropertiesUtils.FILE_CONFIG);
		// Dynamic config path
		this.status.put("kepler_path_dynamic", PropertiesUtils.FILE_DYNAMIC);
		// Version config path
		this.status.put("kepler_path_version", PropertiesUtils.FILE_VERSION);
		// Framework version
		this.status.put("kepler_version", PropertiesUtils.get("kepler.version"));
	}

	@Override
	public Map<String, Object> get() {
		return this.status;
	}
}
