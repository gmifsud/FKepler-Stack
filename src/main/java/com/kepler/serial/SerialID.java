package com.kepler.serial;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.kepler.config.PropertiesUtils;

/**
 * @author kim
 *
 * 2016-02-11
 */
public interface SerialID {

	public static final String SERIAL_DEF = "default";

	public static final String SERIAL_KEY = SerialID.class.getName().toLowerCase() + ".serial";

	/**
	 * Default serialisation strategy
	 */
	public static final String SERIAL_VAL = PropertiesUtils.get(SerialID.SERIAL_KEY, SerialID.SERIAL_DEF);

	/**
	 * Whether a dynamic serialisation strategy (Profile) is allowed
	 */
	public static final boolean DYAMIC = PropertiesUtils.get(SerialID.class.getName().toLowerCase() + ".dynamic", false);

	/**
	 * Get the serialisation strategy
	 * 
	 * @return
	 */
	@JsonProperty
	public byte serial();
}
