package shop;

import java.util.concurrent.atomic.AtomicInteger;

import com.kepler.annotation.Autowired;

@Autowired
public class StageImpl implements Stage {

	private static final AtomicInteger BUSY = new AtomicInteger();

	private static volatile int delay;

	static void work() {
		StageImpl.BUSY.incrementAndGet();
		try {
			Thread.sleep(StageImpl.delay);
		} catch (InterruptedException e) {
			Thread.currentThread().interrupt();
		} finally {
			StageImpl.BUSY.decrementAndGet();
		}
	}

	public void slow(int millis) {
		StageImpl.delay = millis;
	}

	public int busy() {
		return StageImpl.BUSY.get();
	}
}
