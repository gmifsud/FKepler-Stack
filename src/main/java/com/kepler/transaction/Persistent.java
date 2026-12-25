package com.kepler.transaction;

import java.util.List;

import com.kepler.KeplerPersistentException;

/**
 * Transaction persistence
 * 
 * @author KimShen
 *
 */
public interface Persistent {
	
	public String name();
	
	/**
	 * Get the persisted transaction requests not yet deleted
	 * 
	 * @return
	 */
	public List<Request> list();

	/**
	 * Delete a persisted transaction request
	 * 
	 * @param uuid transaction ID
  	 * @throws Exception on execution failure
	 */
	public void release(String uuid) throws KeplerPersistentException;

	/**
	 * Persist a transaction request
	 * 
	 * @param request
  	 * @throws Exception on execution failure
	 */
	public void persist(Request request) throws KeplerPersistentException;
}
