package com.kepler.connection.impl;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertInstanceOf;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeoutException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.Timeout;

import com.kepler.KeplerLocalException;
import com.kepler.KeplerRemoteException;
import com.kepler.KeplerTimeoutException;
import com.kepler.ack.AckTimeOut;
import com.kepler.ack.Status;
import com.kepler.channel.ChannelInvoker;
import com.kepler.channel.impl.DefaultChannelContext;
import com.kepler.config.Profile;
import com.kepler.header.impl.LazyHeaders;
import com.kepler.host.Host;
import com.kepler.host.impl.DefaultHost;
import com.kepler.host.impl.ServerHost;
import com.kepler.protocol.Request;
import com.kepler.service.Service;
import com.kepler.testing.CodecBeans;
import com.kepler.testing.Doubles;
import com.kepler.testing.ScriptedPeer;

/**
 * ACK correlation and timeout through the production client connection: a real DefaultConnect (its own pipeline, InvokerHandler, ACK
 * table and AckFuture) connected over a loopback socket to a {@link ScriptedPeer}. Collaborators outside the ACK path are minimal
 * doubles; the ones whose calls are part of the observable contract (AckTimeOut) record what they receive.
 *
 * The ACK deadline for these requests is 1500 ms (src/test/resources/kepler.conf). Futures are awaited with the no-argument get(),
 * which waits up to that deadline: AckFuture.get(long, TimeUnit) ignores its unit (see docs/testing.md, Known gaps).
 *
 * The worker pool has two threads: one is held by DefaultConnect's establish loop, the other dispatches decoded responses, so
 * responses are applied in the order they arrive.
 */
@Timeout(30)
class DefaultConnectAckTest {

	private static final long DEADLINE_MS = 1500;

	private static final long WAIT_S = 5;

	private static final Service SERVICE = new Service("com.kepler.test.EchoService", "1.0.0");

	private static final AtomicInteger ACKS = new AtomicInteger();

	private final Doubles.RecordingAckTimeOut timeouts = new Doubles.RecordingAckTimeOut();

	private final DefaultChannelContext channels = new DefaultChannelContext();

	private final ExecutorService callers = Executors.newCachedThreadPool();

	private ThreadPoolExecutor threads;

	private DefaultConnect connect;

	private ScriptedPeer peer;

	private ChannelInvoker invoker;

	@BeforeEach
	void connect() throws Exception {
		this.peer = new ScriptedPeer();
		this.threads = new ThreadPoolExecutor(2, 2, 0, TimeUnit.MILLISECONDS, new LinkedBlockingQueue<Runnable>());
		Host local = new DefaultHost("test", "test", "", "client", "", "1", "192.0.2.10", 1, 0, 0);
		// Remote hosts are ServerHosts with a SID (DefaultConnect locks on it); build one as ZkContext does, from a template
		Host remote = new ServerHost.Builder(new ServerHost(new Doubles.FixedPid())).setHost("127.0.0.1").setPort(this.peer.port()).setSid("scripted-peer").setName("peer").toServerHost();
		this.connect = new DefaultConnect(local, new Doubles.NeverQuiet(), CodecBeans.REQUEST_ENCODER, CodecBeans.RESPONSE_DECODER, new Profile(), new DefaultConnects(), new Doubles.PassThroughToken(), this.timeouts, new Doubles.NoopHosts(), this.channels, new Doubles.NoopCollector(), new Doubles.NoAnalyser(), this.threads);
		this.connect.init();
		this.connect.connect(remote);
		// channelActive registers the invoker on the event loop, just after connect() returns
		long until = System.currentTimeMillis() + TimeUnit.SECONDS.toMillis(DefaultConnectAckTest.WAIT_S);
		while (!this.channels.contain(remote) && System.currentTimeMillis() < until) {
			Thread.sleep(10);
		}
		assertTrue(this.channels.contain(remote), "connection to the scripted peer never became active");
		this.invoker = this.channels.get(remote);
	}

	@AfterEach
	void close() throws Exception {
		this.callers.shutdownNow();
		try {
			if (this.connect != null) {
				this.connect.destroy();
			}
		} finally {
			try {
				if (this.threads != null) {
					this.threads.shutdownNow();
				}
			} finally {
				if (this.peer != null) {
					this.peer.close();
				}
			}
		}
	}

	private static Request request(boolean async, String arg) {
		int ack = DefaultConnectAckTest.ACKS.incrementAndGet();
		byte[] bytes = { (byte) (ack >>> 24), (byte) (ack >>> 16), (byte) (ack >>> 8), (byte) ack };
		return CodecBeans.REQUESTS.factory((byte) 1).request(new LazyHeaders(), DefaultConnectAckTest.SERVICE, "echo", async, new Object[] { arg }, new Class<?>[] { String.class }, bytes, (byte) 1);
	}

	/**
	 * Synchronous invoke on a caller thread, as a service proxy would: it blocks until the ACK completes.
	 */
	private Future<Object> call(final Request request) {
		return this.callers.submit(new Callable<Object>() {
			@Override
			public Object call() throws Exception {
				try {
					return DefaultConnectAckTest.this.invoker.invoke(request, null);
				} catch (Exception e) {
					throw e;
				} catch (Throwable e) {
					throw new AssertionError(e);
				}
			}
		});
	}

	@SuppressWarnings("unchecked")
	private Future<Object> async(Request request) throws Throwable {
		return (Future<Object>) this.invoker.invoke(request, null);
	}

	private ScriptedPeer.Inbound next() throws InterruptedException {
		ScriptedPeer.Inbound inbound = this.peer.next(DefaultConnectAckTest.WAIT_S, TimeUnit.SECONDS);
		assertNotNull(inbound, "the peer received no request");
		return inbound;
	}

	private static Throwable cause(Future<Object> future) throws Exception {
		try {
			future.get(DefaultConnectAckTest.WAIT_S, TimeUnit.SECONDS);
		} catch (java.util.concurrent.ExecutionException e) {
			return e.getCause();
		}
		throw new AssertionError("call completed without an exception");
	}

	@Test
	@DisplayName("ACK-001: a synchronous call returns the response the peer sent for its ACK")
	void synchronousCall() throws Exception {
		Request request = DefaultConnectAckTest.request(false, "ping");
		Future<Object> call = this.call(request);

		ScriptedPeer.Inbound inbound = this.next();
		assertArrayEquals(request.ack(), inbound.request().ack());
		assertArrayEquals(new Object[] { "ping" }, inbound.request().args());
		inbound.reply("pong");

		assertEquals("pong", call.get(DefaultConnectAckTest.WAIT_S, TimeUnit.SECONDS));
		assertTrue(this.timeouts.calls.isEmpty());
	}

	@Test
	@DisplayName("ACK-002: responses arriving in reverse order complete the futures that own their ACKs")
	void outOfOrderResponses() throws Throwable {
		Future<Object> first = this.async(DefaultConnectAckTest.request(true, "one"));
		Future<Object> second = this.async(DefaultConnectAckTest.request(true, "two"));
		ScriptedPeer.Inbound inboundFirst = this.next();
		ScriptedPeer.Inbound inboundSecond = this.next();
		assertArrayEquals(new Object[] { "one" }, inboundFirst.request().args());
		assertArrayEquals(new Object[] { "two" }, inboundSecond.request().args());

		inboundSecond.reply("reply:two");
		assertEquals("reply:two", second.get());
		assertFalse(first.isDone(), "the first future completed from the second request's response");

		inboundFirst.reply("reply:one");
		assertEquals("reply:one", first.get());
	}

	@Test
	@DisplayName("ACK-003: a call with no response fails with a timeout after the ACK deadline and reports it to AckTimeOut once")
	void timeout() throws Exception {
		Request request = DefaultConnectAckTest.request(false, "silent");
		long start = System.nanoTime();
		Future<Object> call = this.call(request);
		this.next(); // received, deliberately unanswered

		Throwable thrown = DefaultConnectAckTest.cause(call);
		long elapsed = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - start);

		assertInstanceOf(KeplerTimeoutException.class, thrown);
		assertTrue(elapsed >= DefaultConnectAckTest.DEADLINE_MS, "timed out early: " + elapsed + " ms");
		assertTrue(elapsed < DefaultConnectAckTest.DEADLINE_MS + TimeUnit.SECONDS.toMillis(3), "timed out late: " + elapsed + " ms");
		assertEquals(1, this.timeouts.calls.size());
		Doubles.RecordedTimeout recorded = this.timeouts.calls.get(0);
		assertSame(this.invoker, recorded.invoker);
		assertArrayEquals(request.ack(), recorded.ack.request().ack());
		assertEquals(Status.TIMEOUT, recorded.ack.status());
		// First timeout for this ACK: no transfer statistics recorded yet (Doubles.NoopCollector.peek returns null), so AckFuture reports 1
		assertEquals(1, recorded.times);
	}

	@Test
	@DisplayName("ACK-004: a response arriving after its call timed out is not delivered to a later call")
	void lateResponseIsDropped() throws Throwable {
		Future<Object> stale = this.call(DefaultConnectAckTest.request(false, "slow"));
		ScriptedPeer.Inbound slow = this.next();
		assertInstanceOf(KeplerTimeoutException.class, DefaultConnectAckTest.cause(stale));

		Future<Object> fresh = this.call(DefaultConnectAckTest.request(false, "fast"));
		ScriptedPeer.Inbound fast = this.next();
		slow.reply("stale");
		// The single response worker applies responses in arrival order: once the probe completes, the stale response has been handled
		Future<Object> probe = this.async(DefaultConnectAckTest.request(true, "probe"));
		this.next().reply("probed");
		assertEquals("probed", probe.get());
		// The fresh call must still be waiting. Checked before its own reply is sent, because AckFuture.response() overwrites the
		// stored response unconditionally and would mask a misrouted stale response.
		assertThrows(TimeoutException.class, () -> fresh.get(200, TimeUnit.MILLISECONDS), "the stale response completed the fresh call");
		fast.reply("fresh");

		assertEquals("fresh", fresh.get(DefaultConnectAckTest.WAIT_S, TimeUnit.SECONDS));
		assertTrue(this.invoker == this.channels.get(this.invoker.remote()), "the connection was replaced after the late response");
	}

	@Test
	@DisplayName("ACK-007: get(timeout, unit) on an asynchronous call honours the unit and returns a response that arrives within it")
	void timedGetHonoursUnit() throws Throwable {
		Future<Object> future = this.async(DefaultConnectAckTest.request(true, "timed"));
		ScriptedPeer.Inbound inbound = this.next();
		Future<Object> waiter = this.callers.submit(() -> future.get(1, TimeUnit.SECONDS));
		// Reply well after 1 ms and well within 1 s (and the 1500 ms deadline)
		Thread.sleep(200);
		inbound.reply("in-time");

		assertEquals("in-time", waiter.get(DefaultConnectAckTest.WAIT_S, TimeUnit.SECONDS));
		assertTrue(this.timeouts.calls.isEmpty());
	}

	@Test
	@DisplayName("ACK-005: a failure response surfaces to the caller as KeplerRemoteException carrying the remote exception")
	void remoteFailure() throws Exception {
		Future<Object> call = this.call(DefaultConnectAckTest.request(false, "explode"));
		this.next().fail(new IllegalStateException("boom"));

		Throwable thrown = DefaultConnectAckTest.cause(call);
		assertInstanceOf(KeplerRemoteException.class, thrown);
		assertFalse(thrown instanceof KeplerTimeoutException);
		assertInstanceOf(IllegalStateException.class, thrown.getCause());
		assertEquals("boom", thrown.getCause().getMessage());
	}

	@Test
	@DisplayName("ACK-006: a cancelled asynchronous call stays cancelled when its response arrives later")
	void cancelledCall() throws Throwable {
		Future<Object> future = this.async(DefaultConnectAckTest.request(true, "cancel-me"));
		ScriptedPeer.Inbound inbound = this.next();

		assertTrue(future.cancel(false));
		inbound.reply("too-late");
		// Responses are dispatched in arrival order by the single response worker, so once the probe's response has completed its
		// future, the late response has already been applied
		Future<Object> probe = this.async(DefaultConnectAckTest.request(true, "probe"));
		this.next().reply("probed");
		assertEquals("probed", probe.get());

		assertTrue(future.isCancelled());
		assertThrows(KeplerLocalException.class, () -> future.get());
	}
}
