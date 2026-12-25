package com.kepler.connection.reject;

import java.net.InetSocketAddress;
import java.net.SocketAddress;

import com.kepler.KeplerValidateException;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.connection.Reject;
import com.kepler.protocol.Request;

/**
 * Address check, e.g. [IP1][IP2][IPn]
 * 
 * @author kim
 *
 * 2016-03-09
 */
public class AddressReject implements Reject {

	public static final String ADDRESS_KEY = AddressReject.class.getName().toLowerCase() + ".address";

	private static final String ADDRESS_VAL = PropertiesUtils.get(AddressReject.ADDRESS_KEY, "");

	private static final String NAME = "address";

	private final Profile profile;

	public AddressReject(Profile profile) {
		super();
		this.profile = profile;
	}

	@Override
	public void reject(Request request, SocketAddress address) throws KeplerValidateException {
		String rejects = PropertiesUtils.profile(this.profile.profile(request.service()), AddressReject.ADDRESS_KEY, AddressReject.ADDRESS_VAL);
		// Throw if request rejection is enabled for the service
		if (rejects.matches(".*\\[" + InetSocketAddress.class.cast(address).getHostName() + "\\].*")) {
			throw new KeplerValidateException("Reject: " + request.service() + " from " + address + " ... ");
		}
	}

	@Override
	public String name() {
		return AddressReject.NAME;
	}
}
