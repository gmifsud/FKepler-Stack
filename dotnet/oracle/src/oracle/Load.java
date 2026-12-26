package oracle;

import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Calls without a pause while the harness replaces the providers, and counts what fails.
 */
class Load {

	static void run(final OracleService service, int callers, int seconds) throws Exception {
		System.out.println("READY");
		final long end = System.nanoTime() + seconds * 1000000000L;
		final AtomicLong calls = new AtomicLong();
		final AtomicLong failures = new AtomicLong();
		final CountDownLatch done = new CountDownLatch(callers);
		for (int caller = 0; caller < callers; caller++) {
			new Thread(() -> {
				while (System.nanoTime() < end) {
					String text = "call " + calls.incrementAndGet();
					try {
						if (!text.equals(service.text(text))) {
							throw new IllegalStateException("The reply belongs to another call");
						}
					} catch (Throwable e) {
						// The first few explain the rest
						if (failures.incrementAndGet() <= 3) {
							System.out.println("FAILED " + e);
						}
					}
				}
				done.countDown();
			}).start();
		}
		done.await();
		System.out.println(String.format("LOAD calls=%d failures=%d", calls.get(), failures.get()));
	}
}
