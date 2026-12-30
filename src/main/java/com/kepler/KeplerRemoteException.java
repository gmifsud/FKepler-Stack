package com.kepler;

import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.annotation.JsonInclude.Include;
import com.fasterxml.jackson.annotation.JsonProperty;
import com.kepler.failure.Coded;

/**
 * @author kim 2015-08-28
 */
public class KeplerRemoteException extends KeplerException implements Coded {

	private static final long serialVersionUID = 1L;

	@JsonProperty("code")
	@JsonInclude(Include.NON_NULL)
	private String code;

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

	@Override
	public String code() {
		return this.code;
	}

	@Override
	public KeplerRemoteException code(String code) {
		this.code = code;
		return this;
	}
}
