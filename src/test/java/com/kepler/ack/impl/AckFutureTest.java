package com.kepler.ack.impl;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.concurrent.Executor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.Timeout;

import com.kepler.KeplerTimeoutException;
import com.kepler.ack.Status;
import com.kepler.config.Profile;
import com.kepler.header.impl.LazyHeaders;
import com.kepler.host.impl.DefaultHost;
import com.kepler.protocol.impl.DefaultRequest;
import com.kepler.protocol.impl.DefaultResponse;
import com.kepler.service.Service;
import com.kepler.testing.Doubles;

/**
 * AckFuture's state machine under races that a socket cannot reproduce on demand. The test drives AckFuture directly and uses its
 * monitor (AckFuture synchronises on itself) to place a response exactly where the race needs it.
 *
 * The ACK deadline is 1500 ms (src/test/resources/kepler.conf).
 */
@Timeout(30)
class AckFutureTest {

	private static final byte SERIAL = 1;

	private static final byte[] ACK = { 4, 2 };

	private static final Executor DIRECT = Runnable::run;

	private final Doubles.RecordingAckTimeOut timeouts = new Doubles.RecordingAckTimeOut();

	private final Doubles.RecordingAcks acks = new Doubles.RecordingAcks();

	private AckFuture future() {
		DefaultRequest request = new DefaultRequest(AckFutureTest.ACK, new LazyHeaders(), new Service("com.kepler.test.EchoService", "1.0.0"), "echo", true, new Object[] { "ping" }, new Class<?>[] { String.class }, AckFutureTest.SERIAL);
		DefaultHost host = new DefaultHost("test", "test", "", "peer", "", "2", "127.0.0.1", 1, 0, 0);
		return new AckFuture(new Doubles.NoAnalyser(), new Doubles.FixedInvoker(host, host), this.timeouts, new Doubles.NoopCollector(), AckFutureTest.DIRECT, null, request, new Profile(), new Doubles.NeverQuiet()).acks(this.acks);
	}

	private static DefaultResponse response(Object value) {
		return new DefaultResponse(AckFutureTest.SERIAL, AckFutureTest.ACK, value);
	}

	@Test
	@DisplayName("ACK-008: a response delivered while the caller's timed wait expires is returned, not reported as a timeout")
	void responseAtDeadline() throws Exception {
		AckFuture future = this.future();
		AtomicReference<Object> result = new AtomicReference<Object>();
		AtomicReference<Throwable> failure = new AtomicReference<Throwable>();
		Thread caller = new Thread(() -> {
			try {
				result.set(future.get(1000, TimeUnit.MILLISECONDS));
			} catch (Throwable e) {
				failure.set(e);
			}
		});
		caller.start();
		long until = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
		while (caller.getState() != Thread.State.TIMED_WAITING && System.nanoTime() < until) {
			Thread.sleep(1);
		}
		assertEquals(Thread.State.TIMED_WAITING, caller.getState(), "the caller never started waiting");

		// Hold the monitor across the caller's 1000 ms timeout (within the 1500 ms deadline): its wait expires but it cannot re-enter
		// until the response is stored. The wide timeout leaves this thread 1000 ms to take the monitor after seeing TIMED_WAITING.
		synchronized (future) {
			Thread.sleep(1200);
			future.response(AckFutureTest.response("at-deadline"));
		}
		caller.join(TimeUnit.SECONDS.toMillis(5));

		assertNull(failure.get(), () -> "the completed call failed: " + failure.get());
		assertEquals("at-deadline", result.get());
		assertEquals(Status.DONE, future.status());
		assertTrue(this.timeouts.calls.isEmpty(), "a completed call was reported to AckTimeOut");
	}

	@Test
	@DisplayName("ACK-009: a second response for the same ACK does not replace the one the caller has not read yet")
	void secondResponseDoesNotReplaceFirst() throws Exception {
		AckFuture future = this.future();
		future.response(AckFutureTest.response("first"));
		future.response(AckFutureTest.response("second"));

		assertEquals("first", future.get());
		assertEquals(Status.DONE, future.status());
		assertEquals(1, this.acks.removed.size(), "the ACK was not removed exactly once");
	}

	@Test
	@Timeout(5)
	@DisplayName("ACK-010: get with a timeout shorter than one millisecond times out instead of waiting without limit")
	void subMillisecondTimeout() throws Exception {
		AckFuture future = this.future();

		assertThrows(KeplerTimeoutException.class, () -> future.get(500, TimeUnit.MICROSECONDS));
		assertEquals(Status.TIMEOUT, future.status());
		assertEquals(1, this.timeouts.calls.size());
	}
}
