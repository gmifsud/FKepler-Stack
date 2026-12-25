package com.kepler.admin.transfer.impl;

import com.kepler.ack.Status;
import com.kepler.admin.transfer.Transfer;
import com.kepler.config.PropertiesUtils;
import com.kepler.host.Host;
import com.kepler.org.apache.commons.lang.builder.ToStringBuilder;
import com.kepler.service.Service;
import com.kepler.trace.TraceCauses;

/**
 * @author KimShen
 *
 */
public class DefaultTransfer implements Transfer {

	/**
	 * Freeze threshold (default 127 rounds)
	 */
	private static final int FREEZE = PropertiesUtils.get(DefaultTransfer.class.getName().toLowerCase() + ".freeze", Byte.MAX_VALUE);

	/**
	 * Record a max trace when the threshold is exceeded (default 5x)
	 */
	private static final double THRESHOLD = PropertiesUtils.get(DefaultTransfer.class.getName().toLowerCase() + ".threshold", 5);

	private static final long serialVersionUID = 1L;

	/**
	 * Not serialised
	 */
	transient private final TraceCauses trace;

	private final Service service;

	private final String method;

	private final Host target;

	private final Host local;

	private long rtt;

	private long max;

	private long total;

	private long freeze;

	private long timeout;

	private long exception;

	/**
	 * Actual first collection time
	 */
	volatile private long timestamp;

	public DefaultTransfer(TraceCauses trace, Service service, String method, Host local, Host target) {
		super();
		this.trace = trace;
		this.local = local;
		this.target = target;
		this.method = method;
		this.service = service;
		this.timestamp = System.currentTimeMillis();
	}

	/**
	 * Record a trace if the current max exceeds the average elapsed time by the threshold factor
	 */
	private void max4trace() {
		double max = new Double(this.max);
		double avg = this.rtt / this.total;
		if (max / avg > DefaultTransfer.THRESHOLD) {
			this.trace.put(this.service, this.method, "Warning request. [max=" + max + "(ms)][avg=" + avg + "]");
		}
	}

	/**
	 * Freeze after N consecutive rounds with no requests; used to clean up transfers once a host goes permanently offline
	 * 
	 * @return
	 */
	public boolean freezed() {
		if (this.total == 0) {
			return (this.freeze++) > DefaultTransfer.FREEZE;
		} else {
			// Any valid request resets the counter
			this.freeze = 0;
			return false;
		}
	}

	@Override
	public Host local() {
		return this.local;
	}

	@Override
	public Host target() {
		return this.target;
	}

	public long rtt() {
		return this.rtt;
	}

	public long max() {
		return this.max;
	}

	public long total() {
		return this.total;
	}

	public long timeout() {
		return this.timeout;
	}

	public long exception() {
		return this.exception;
	}

	public long timestamp() {
		return this.timestamp;
	}

	public boolean actived() {
		return this.total != 0;
	}

	public DefaultTransfer touch() {
		this.total++;
		return this;
	}

	public DefaultTransfer rtt(long rtt) {
		this.rtt += rtt;
		// Update the maximum elapsed time
		if (this.max < this.rtt) {
			this.max = this.rtt;
			this.max4trace();
		}
		return this;
	}

	public DefaultTransfer timeout(Status status) {
		if (status.equals(Status.TIMEOUT)) {
			this.timeout++;
		}
		return this;
	}

	public DefaultTransfer exception(Status status) {
		if (status.equals(Status.EXCEPTION)) {
			this.exception++;
		}
		return this;
	}

	public void reset() {
		this.rtt = 0;
		this.max = 0;
		this.total = 0;
		this.timeout = 0;
		this.exception = 0;
		this.timestamp = System.currentTimeMillis();
	}

	public String toString() {
		return ToStringBuilder.reflectionToString(this);
	}
}
