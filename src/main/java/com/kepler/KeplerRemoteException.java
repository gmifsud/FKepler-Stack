package com.kepler;

/**
 * @author kim 2015-08-28
 */
public class KeplerRemoteException extends KeplerException {

	private static final long serialVersionUID = 1L;

	public KeplerRemoteException(String e) {
		super(e);
	}

	public KeplerRemoteException(Throwable e) {
		super(e);
	}

	/**
	 * Get the root exception (recursively)
	 * 
	 * @return
	 */
	public Throwable cause() {
		return super.getCause() != null ? super.getCause() : this;
	}
}
