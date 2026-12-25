package com.kepler.token.impl;

import com.kepler.KeplerValidateException;
import com.kepler.channel.ChannelInvoker;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;
import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.protocol.Request;
import com.kepler.token.TokenContext;

/**
 * Requires Profile to be enabled
 * 
 * @author kim
 *
 * 2016-04-20
 */
public class AccessTokenContext implements TokenContext {

	/**
	 * Config key for the access token (resolved per profile)
	 */
	public static final String TOKEN_PROFILE_KEY = AccessTokenContext.class.getName().toLowerCase() + ".token_profile";

	private static final String TOKEN_PROFILE_DEF = PropertiesUtils.get(AccessTokenContext.TOKEN_PROFILE_KEY, null);

	private static final boolean ENABLED = PropertiesUtils.get(AccessTokenContext.class.getName().toLowerCase() + ".enabled", false);

	/**
	 * Header that carries the token
	 */
	private static final String TOKEN_HEADER = PropertiesUtils.get(AccessTokenContext.class.getName().toLowerCase() + ".token_header", "token_header");

	private final Profile profile;

	public AccessTokenContext(Profile profile) {
		super();
		this.profile = profile;
	}

	@Override
	public boolean actived() {
		return Headers.ENABLED && AccessTokenContext.ENABLED;
	}

	/*
	 * Hard dependency on Headers.ENABLED
	 */
	@Override
	public Request set(Request request, ChannelInvoker invoker) {
		// Get the service-level access token
		String token = PropertiesUtils.profile(this.profile.profile(request.service()), AccessTokenContext.TOKEN_PROFILE_KEY, AccessTokenContext.TOKEN_PROFILE_DEF);
		request.put(AccessTokenContext.TOKEN_HEADER, token);
		return request;
	}

	@Override
	public Request valid(Request request) throws KeplerValidateException {
		// If validation is enabled
		if (AccessTokenContext.ENABLED && !StringUtils.equals(PropertiesUtils.profile(this.profile.profile(request.service()), AccessTokenContext.TOKEN_PROFILE_KEY, AccessTokenContext.TOKEN_PROFILE_DEF), request.get(AccessTokenContext.TOKEN_HEADER))) {
			throw new KeplerValidateException("Unvalid access token for Request: " + request);
		}
		return request;
	}
}
