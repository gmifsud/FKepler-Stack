package com.kepler.generic.reflect.convert;

/**
 * @author KimShen
 *
 */
public enum ConvertorPriority {

	DEFAULT(100), HIGH(50), LOW(150);

	private int priority;

	private ConvertorPriority(int priority) {
		this.priority = priority;
	}

	/**
	 * Get the priority
	 * 
	 * @return
	 */
	public int priority() {
		return this.priority;
	}
}
