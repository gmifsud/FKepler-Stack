package com.kepler.ack;

/**
 * Ack collection
 * 
 * @author KimShen
 *
 */
public interface Acks {

	/**
	 * Remove ACK
	 * 
	 * @param ack
	 * @return
	 */
	public Ack remove(byte[] ack);
}
