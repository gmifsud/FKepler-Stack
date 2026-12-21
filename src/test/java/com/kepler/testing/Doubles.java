package com.kepler.testing;

import java.lang.reflect.Method;
import java.util.Collection;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CopyOnWriteArrayList;

import com.kepler.KeplerValidateException;
import com.kepler.ack.Ack;
import com.kepler.ack.AckTimeOut;
import com.kepler.ack.Acks;
import com.kepler.admin.transfer.Collector;
import com.kepler.admin.transfer.Transfer;
import com.kepler.admin.transfer.Transfers;
import com.kepler.channel.ChannelInvoker;
import com.kepler.generic.reflect.analyse.Fields;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.host.Host;
import com.kepler.host.Hosts;
import com.kepler.host.HostsContext;
import com.kepler.main.Pid;
import com.kepler.protocol.Request;
import com.kepler.service.Quiet;
import com.kepler.service.Service;
import com.kepler.token.TokenContext;

/**
 * Minimal collaborators for the ACK path. Each is either recording (its calls are part of the asserted contract) or inert (outside the
 * behaviour under test); see docs/testing.md, Boundaries under test.
 */
public final class Doubles {

	private Doubles() {
	}

	public static final class FixedPid implements Pid {

		@Override
		public String pid() {
			return "2";
		}
	}

	public static final class RecordedTimeout {

		public final ChannelInvoker invoker;

		public final Ack ack;

		public final long times;

		private RecordedTimeout(ChannelInvoker invoker, Ack ack, long times) {
			this.invoker = invoker;
			this.ack = ack;
			this.times = times;
		}
	}

	public static final class RecordingAckTimeOut implements AckTimeOut {

		public final List<RecordedTimeout> calls = new CopyOnWriteArrayList<RecordedTimeout>();

		@Override
		public void timeout(ChannelInvoker invoker, Ack ack, long times) {
			this.calls.add(new RecordedTimeout(invoker, ack, times));
		}
	}

	public static final class PassThroughToken implements TokenContext {

		@Override
		public boolean actived() {
			return false;
		}

		@Override
		public Request set(Request request, ChannelInvoker invoker) {
			return request;
		}

		@Override
		public Request valid(Request request) throws KeplerValidateException {
			return request;
		}
	}

	public static final class NeverQuiet implements Quiet {

		@Override
		public boolean quiet(Request request, Method method, Class<? extends Throwable> throwable) {
			return false;
		}

		@Override
		public boolean quiet(Request request, Class<? extends Throwable> throwable) {
			return false;
		}

		@Override
		public boolean print(Request request, Method method, Throwable throwable) {
			return true;
		}

		@Override
		public boolean print(Request request, Throwable throwable) {
			return true;
		}
	}

	/**
	 * peek returns null: AckFuture then reports a first timeout (times = 1).
	 */
	public static final class NoopCollector implements Collector {

		@Override
		public void collect(Ack ack) {
		}

		@Override
		public Transfer peek(Ack ack) {
			return null;
		}

		@Override
		public Collection<Transfers> transfers() {
			return Collections.emptyList();
		}
	}

	public static final class NoopHosts implements HostsContext {

		@Override
		public void ban(Host host) {
		}

		@Override
		public void active(Host host) {
		}

		@Override
		public void remove(Host host, Service service) {
		}

		@Override
		public Hosts getOrCreate(Service service) {
			throw new UnsupportedOperationException();
		}

		@Override
		public Map<Service, Hosts> hosts() {
			return Collections.emptyMap();
		}
	}

	/**
	 * Generic response correction is off by default (AckFuture.CORRECT_ACTIVED), so the analyser is never consulted.
	 */
	public static final class NoAnalyser implements FieldsAnalyser {

		@Override
		public Fields get(Class<?> clazz) {
			throw new UnsupportedOperationException();
		}

		@Override
		public Fields[] get(Method method) {
			throw new UnsupportedOperationException();
		}

		@Override
		public Fields get(Class<?> clazz, Class<?>[] extension) {
			throw new UnsupportedOperationException();
		}
	}

	/**
	 * Records the ACKs AckFuture removes once a call completes.
	 */
	public static final class RecordingAcks implements Acks {

		public final List<byte[]> removed = new CopyOnWriteArrayList<byte[]>();

		@Override
		public Ack remove(byte[] ack) {
			this.removed.add(ack);
			return null;
		}
	}

	/**
	 * A channel invoker that is never invoked: AckFuture only reads its hosts (for messages) and hands it to AckTimeOut.
	 */
	public static final class FixedInvoker implements ChannelInvoker {

		private final Host local;

		private final Host remote;

		public FixedInvoker(Host local, Host remote) {
			this.local = local;
			this.remote = remote;
		}

		@Override
		public Object invoke(Request request, Method method) throws Throwable {
			throw new UnsupportedOperationException();
		}

		@Override
		public boolean actived() {
			return true;
		}

		@Override
		public Host local() {
			return this.local;
		}

		@Override
		public Host remote() {
			return this.remote;
		}

		@Override
		public void close() {
		}

		@Override
		public void release() {
		}

		@Override
		public void releaseAtOnce() {
		}
	}
}
