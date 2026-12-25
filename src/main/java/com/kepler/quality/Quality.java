package com.kepler.quality;

/**
 * Tracks the number of requests currently executing
 * 
 * @author kim
 */
public interface Quality {

	/**
	 * Accumulate idle count
	 */
	public void idle();

	/**
	 * Accumulate circuit-break count
	 */
	public void breaking();

	/**
	 * Accumulate degradation count
	 */
	public void demoting();

	/**
	 * Maximum wait
	 * 
	 * @param waiting
	 */
	public void waiting(long waiting);

	/**
	 * Accumulated circuit breaks (resets the internal counter)
	 * 
	 * @return
	 */
	public long getBreakingAndReset();

	/**
	 * Accumulated degradations (resets the internal counter)
	 * 
	 * @return
	 */
	public long getDemotingAndReset();

	/**
	 * Maximum wait (resets the internal counter)
	 * 
	 * @return
	 */
	public long getWaitingAndReset();

	/**
	 * Accumulated idle count (resets the internal counter)
	 * 
	 * @return
	 */
	public long getIdleAndReset();
}
