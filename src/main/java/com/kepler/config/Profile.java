package com.kepler.config;

import java.util.HashMap;
import java.util.Map;

import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.service.Service;

/**
 * Profile
 * 
 * @author kim 2015-11-16
 */
public class Profile {

	/**
	 * Whether profiles are enabled
	 */
	private static final boolean ENABLED = PropertiesUtils.get(Profile.class.getName().toLowerCase() + ".enabled", false);

	private final Map<Service, String> profiles = new HashMap<Service, String>();

	/**
	 * If no profile is given, use the fully qualified class name as the profile
	 * 
	 * @param service
	 * @param profile
	 * @return
	 */
	public Profile add(Service service, String profile) {
		// If the profile is empty (Null | "") use the fully qualified class name
		this.profiles.put(service, StringUtils.isEmpty(profile) ? service.service().toLowerCase() : profile);
		return this;
	}

	public String profile(Service service) {
		return Profile.ENABLED ? this.profiles.get(service) : null;
	}
}
