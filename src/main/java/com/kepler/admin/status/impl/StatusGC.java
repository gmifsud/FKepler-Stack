package com.kepler.admin.status.impl;

import java.lang.management.GarbageCollectorMXBean;
import java.lang.management.ManagementFactory;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.TimeUnit;

import com.kepler.admin.status.Refresh;
import com.kepler.config.PropertiesUtils;

/**
 * @author kim 2016-01-02
 */
public class StatusGC extends StatusDynamic implements Refresh {

	// Maximum number of samples collected (per period)
	private static final byte MAX = PropertiesUtils.get(StatusGC.class.getName().toLowerCase() + ".max", (byte) 10);

	private final List<GarbageCollectorMXBean> collector = ManagementFactory.getGarbageCollectorMXBeans();

	// Last statistics snapshot
	private final Map<String, Long> snapshot = new HashMap<String, Long>();

	public StatusGC() {
		super(StatusGC.names());
		this.init();
	}

	/**
	 * Get the GC collector names
	 * 
	 * @return
	 */
	private static String[] names() {
		List<GarbageCollectorMXBean> collector = ManagementFactory.getGarbageCollectorMXBeans();
		String[] names = new String[collector.size()];
		for (int index = 0; index < collector.size(); index++) {
			names[index] = collector.get(index).getName();
		}
		return names;
	}

	// Initialise the snapshot
	private void init() {
		for (GarbageCollectorMXBean each : this.collector) {
			this.snapshot.put(each.getName(), 0L);
		}
	}

	@Override
	public void refresh() {
		// Current time (seconds)
		long current = TimeUnit.SECONDS.convert(System.currentTimeMillis(), TimeUnit.SECONDS);
		for (GarbageCollectorMXBean each : this.collector) {
			// Get total GC time
			long time = each.getCollectionTime();
			// Add the GC time for this round
			super.add(each.getName(), current, time - this.snapshot.get(each.getName()));
			// Update the GC snapshot time
			this.snapshot.put(each.getName(), time);
		}
	}

	@Override
	protected byte max() {
		return StatusGC.MAX;
	}
}
