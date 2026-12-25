package com.kepler.admin;

import java.util.concurrent.Delayed;
import java.util.concurrent.TimeUnit;

/**
 * @author kim
 *
 * 2016-02-10
 */
abstract public class PeriodTask implements Delayed {

	protected long deadline;

	/**
	 * Prepare the next period deadline
	 */
	protected PeriodTask prepare() {
		this.deadline = System.currentTimeMillis() + this.period();
		return this;
	}

	public int compareTo(Delayed o) {
		return this.getDelay(TimeUnit.SECONDS) >= o.getDelay(TimeUnit.SECONDS) ? 1 : -1;
	}

	public long getDelay(TimeUnit unit) {
		return unit.convert(this.deadline - System.currentTimeMillis(), TimeUnit.MILLISECONDS);
	}

	public void command() {
		if (this.enabled()) {
			this.doing();
		}
	}

	/**
	 * Actual execution
	 * 
	 */
	abstract protected void doing();

	/**
	 * Period length
	 * 
	 * @return
	 */
	abstract protected long period();

	abstract protected boolean enabled();
}
