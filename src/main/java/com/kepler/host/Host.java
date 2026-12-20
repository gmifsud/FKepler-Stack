package com.kepler.host;

import java.io.Serializable;
import java.util.UUID;

import com.kepler.config.PropertiesUtils;
import com.kepler.org.apache.commons.lang.StringUtils;

/**
 * @author kim 2015-07-08
 */
public interface Host extends Serializable {

	public static final String PRIORITY_KEY = Host.class.getName().toLowerCase() + ".priority";

	/**
	 * Actual host priority
	 */
	public static final int PRIORITY_DEF = Math.min(10, PropertiesUtils.get(Host.PRIORITY_KEY, 5));

	public static final String TAG_DEF = "";

	public static final String TAG_KEY = Host.class.getName().toLowerCase() + ".tag";

	/**
	 * Host Tag
	 */
	public static final String TAG_VAL = PropertiesUtils.get(Host.TAG_KEY, Host.TAG_DEF);

	/**
	 * Host Tag separator
	 */
	public static final String TAG_MULTI = PropertiesUtils.get(Host.class.getName().toLowerCase() + ".tag_multi", ",");

	/**
	 * Host token
	 */
	public static final String TOKEN_KEY = Host.class.getName().toLowerCase() + ".token";

	public static final String TOKEN_VAL = PropertiesUtils.get(Host.TOKEN_KEY, UUID.randomUUID().toString());

	/**
	 * Host name, defaults to unknow (used by Admin)
	 */
	public static final String NAME = PropertiesUtils.get(Host.class.getName().toLowerCase() + ".name", "unknow");

	/**
	 * Physical location
	 */
	public static final String LOCATION = PropertiesUtils.get(Host.class.getName().toLowerCase() + ".location", "").toLowerCase();

	/**
	 * Default host group
	 */
	public static final String GROUP_DEF = "unknow";

	/**
	 * Host group, defaults to the USER environment variable (used by Admin)
	 */
	public static final String GROUP_VAL = PropertiesUtils.get(Host.class.getName().toLowerCase() + ".group", StringUtils.defaultString(System.getenv("USER"), Host.GROUP_DEF));

	public static final String LOOP = "localhost";

	/**
	 * Host feature set
	 */
	public static final int FEATURE = 1;

	public int port();

	public int feature();

	public int priority();

	/**
	 * Server id
	 * 
	 * @return
	 */
	public String sid();

	/**
	 * Process ID
	 * 
	 * @return
	 */
	public String pid();

	public String tag();

	public String host();

	public String name();

	public String token();

	public String group();

	/**
	 * IP + Port
	 * 
	 * @return
	 */
	public String address();

	/**
	 * Physical location
	 * 
	 * @return
	 */
	public String location();

	/**
	 * Whether this is the local loopback
	 * 
	 * @param host
	 * @return
	 */
	public boolean loop(Host host);

	public boolean loop(String host);
}
