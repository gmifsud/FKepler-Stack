package com.kepler;

import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.annotation.JsonInclude.Include;
import com.fasterxml.jackson.annotation.JsonProperty;
import com.kepler.failure.Coded;

/**
 * @author kim 2015-08-28
 */
public class KeplerRoutingException extends KeplerLocalException implements Coded {

	private static final long serialVersionUID = 1L;

	@JsonProperty("code")
	@JsonInclude(Include.NON_NULL)
	private String code;
	
	public KeplerRoutingException(String e) {
		super(e);
	}

	@Override
	public String code() {
		return this.code;
	}

	@Override
	public KeplerRoutingException code(String code) {
		this.code = code;
		return this;
	}
}
