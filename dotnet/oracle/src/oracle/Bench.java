package oracle;

import java.lang.management.GarbageCollectorMXBean;
import java.lang.management.ManagementFactory;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Closed-loop load: each caller sends its next call when the previous one returns. See docs/dotnet-port/performance.md.
 */
class Bench {

	private static final List<String> TAGS = Arrays.asList("x", "y");

	static void run(final OracleService service, final int callers, int warmSeconds, int seconds) throws Exception {
		List<String> collectors = new ArrayList<String>();
		for (GarbageCollectorMXBean each : ManagementFactory.getGarbageCollectorMXBeans()) {
			collectors.add(each.getName());
		}
		System.out.println(String.format("JVM java=%s collectors=%s heap_mb=%d", System.getProperty("java.version"), collectors, Runtime.getRuntime().maxMemory() >> 20));
		Bench.phase(service, callers, warmSeconds);
		long[][] samples = Bench.phase(service, callers, seconds);
		int total = 0;
		for (long[] each : samples) {
			total += each.length;
		}
		long[] all = new long[total];
		int offset = 0;
		for (long[] each : samples) {
			System.arraycopy(each, 0, all, offset, each.length);
			offset += each.length;
		}
		Arrays.sort(all);
		System.out.println(String.format("BENCH callers=%d calls=%d per_second=%d p50_us=%d p99_us=%d", callers, total, total / seconds, all[total / 2] / 1000, all[(int) (total * 0.99)] / 1000));
	}

	private static long[][] phase(final OracleService service, int callers, int seconds) throws Exception {
		final long end = System.nanoTime() + seconds * 1000000000L;
		final long[][] samples = new long[callers][];
		final CountDownLatch done = new CountDownLatch(callers);
		final AtomicLong failures = new AtomicLong();
		for (int caller = 0; caller < callers; caller++) {
			final int slot = caller;
			new Thread(() -> {
				long[] mine = new long[1 << 16];
				int count = 0;
				try {
					Order order = Order.sample();
					for (long start = System.nanoTime(); start < end; start = System.nanoTime()) {
						service.order(order, Bench.TAGS);
						if (count == mine.length) {
							mine = Arrays.copyOf(mine, count * 2);
						}
						mine[count++] = System.nanoTime() - start;
					}
				} catch (Throwable e) {
					failures.incrementAndGet();
					e.printStackTrace();
				}
				samples[slot] = Arrays.copyOf(mine, count);
				done.countDown();
			}).start();
		}
		done.await();
		if (failures.get() != 0) {
			throw new IllegalStateException(failures.get() + " callers failed");
		}
		return samples;
	}
}
