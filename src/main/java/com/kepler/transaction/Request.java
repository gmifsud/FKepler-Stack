package com.kepler.transaction;

import java.io.Serializable;

import com.kepler.header.Headers;

/**
 * Transaction request
 * 
 * @author KimShen
 *
 */
public interface Request extends Serializable {

	/**
	 * Get the transaction ID
	 * 
	 * @return
	 */
	public String uuid();

	/**
	 * Get the request arguments
	 * 
	 * @return
	 */
	public Object[] args();

	/**
	 * Rollback entry point
	 * 
	 * @return
	 */
	public Location location();

	/**
	 * Get the Header context
	 * 
	 * @return
	 */
	public Headers headers();

	/**
	 * Set the Headers context (callback)
	 * 
	 * @param headers
	 * @return
	 */
	public Request headers(Headers headers);
}
