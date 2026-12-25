package com.kepler.connection.reject;

import java.net.SocketAddress;

import com.kepler.KeplerValidateException;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.connection.Reject;
import com.kepler.protocol.Request;

/**
 * Whether access to the given service is rejected
 * 
 * @author kim
 *
 * 2016-03-09
 */
public class ServiceReject implements Reject {

	public static final String REJECT_KEY = ServiceReject.class.getName().toLowerCase() + ".reject";

	private static final boolean REJECT_VAL = PropertiesUtils.get(ServiceReject.REJECT_KEY, false);

	private static final String NAME = "service";

	private final Profile profile;

	public ServiceReject(Profile profile) {
		super();
		this.profile = profile;
	}

	@Override
	public void reject(Request request, SocketAddress address) throws KeplerValidateException {
		// Throw if request rejection is enabled for the service
		if (PropertiesUtils.profile(this.profile.profile(request.service()), ServiceReject.REJECT_KEY, ServiceReject.REJECT_VAL)) {
			throw new KeplerValidateException("Reject: " + request.service() + " from " + address + " ... ");
		}
	}

	@Override
	public String name() {
		return ServiceReject.NAME;
	}
}
