package com.kepler;

import com.fasterxml.jackson.annotation.JsonInclude;
import com.fasterxml.jackson.annotation.JsonInclude.Include;
import com.fasterxml.jackson.annotation.JsonProperty;
import com.kepler.failure.Coded;

/**
 * @author kim 2015-07-08
 */
public class KeplerValidateException extends KeplerLocalException implements Coded {

	private static final long serialVersionUID = 1L;

	@JsonProperty("code")
	@JsonInclude(Include.NON_NULL)
	private String code;

	public KeplerValidateException(String e) {
		super(e);
	}

	public KeplerValidateException(Throwable e) {
		super(e);
	}

	@Override
	public String code() {
		return this.code;
	}

	@Override
	public KeplerValidateException code(String code) {
		this.code = code;
		return this;
	}
}
