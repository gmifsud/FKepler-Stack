package com.kepler.connection.reject;

import java.net.SocketAddress;

import com.kepler.KeplerValidateException;
import com.kepler.config.Profile;
import com.kepler.connection.Reject;
import com.kepler.protocol.Request;

/**
 * Combined Service/Address
 * 
 * @author kim
 *
 * 2016-03-09
 */
public class ComplexReject implements Reject {

	private static final String NAME = "complex";

	private final ServiceReject reject4service;

	private final AddressReject reject4address;

	public ComplexReject(Profile profile) {
		super();
		this.reject4service = new ServiceReject(profile);
		this.reject4address = new AddressReject(profile);
	}

	@Override
	public void reject(Request request, SocketAddress address) throws KeplerValidateException {
		// Reject only when both Service && Address reject
		try {
			this.reject4address.reject(request, address);
		} catch (KeplerValidateException exception) {
			this.reject4service.reject(request, address);
		}
	}

	@Override
	public String name() {
		return ComplexReject.NAME;
	}
}
