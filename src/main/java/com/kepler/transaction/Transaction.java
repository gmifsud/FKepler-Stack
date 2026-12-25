package com.kepler.transaction;

/**
 * Transaction context
 * 
 * @author KimShen
 *
 */
public interface Transaction {

	/**
	 * Commit the transaction
	 * 
	 * @param request transaction request
	 * @param invoker invoker
	 * @return 
 	 * @throws Exception on execution failure
	 */
	public Object commit(Request request, Invoker invoker) throws Exception;
}
