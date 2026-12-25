package com.kepler.config;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.file.CopyOption;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.nio.file.StandardCopyOption;
import java.util.Collections;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.Map;
import java.util.Properties;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.util.ResourceUtils;

import com.kepler.org.apache.commons.lang.StringUtils;

/**
 * @author KimShen
 *
 */
public class PropertiesUtils {

	/**
	 * Physical path of the dynamic config file (priority 2)
	 */
	public static final String FILE_DYNAMIC = System.getProperty("dynamic", "classpath:kepler.dynamic");

	/**
	 * Physical path of the version file (priority 1)
	 */
	public static final String FILE_VERSION = System.getProperty("version", "classpath:kepler.version");

	/**
	 * Physical path of the framework config file (priority 0)
	 */
	public static final String FILE_CONFIG = System.getProperty("conf", "classpath:kepler.conf");

	/**
	 * Whether to back up the current config before a new config takes effect
	 */
	private static final boolean BACKUP = Boolean.valueOf(System.getProperty("backup", "false"));

	/**
	 * Whether to write the config back to disk when a new config takes effect
	 */
	private static final boolean UPDATE = Boolean.valueOf(System.getProperty("update", "false"));

	private static final Log LOGGER = LogFactory.getLog(PropertiesUtils.class);

	/**
	 * Current config data (in-memory snapshot)
	 */
	volatile private static Map<String, String> PROPERTIES;

	/**
	 * Flag: whether already initialised
	 */
	private static boolean INITED = false;

	/**
	 * Initialise config, implicitly
	 */
	static {
		PropertiesUtils.init();
	}

	/**
	 * Initialise config (reserved for manual use)
	 */
	public static void init() {
		if (!PropertiesUtils.INITED) {
			PropertiesUtils.init((PropertiesUtils.PROPERTIES = new HashMap<String, String>()));
			PropertiesUtils.INITED = true;
		}
	}

	/**
	 * Read config files into the given Map, Config(0) -> Version(1) -> Dynamic(2). Higher-priority config overrides lower-priority config.
	 * 
	 * @param to
	 * @return
	 */
	private static Map<String, String> init(Map<String, String> to) {
		Properties properties = new Properties();
		PropertiesUtils.LOGGER.info("Loading config file: " + PropertiesUtils.FILE_CONFIG);
		PropertiesUtils.loading(PropertiesUtils.FILE_CONFIG, properties);
		PropertiesUtils.LOGGER.info("Loading version file: " + PropertiesUtils.FILE_VERSION);
		PropertiesUtils.loading(PropertiesUtils.FILE_VERSION, properties);
		PropertiesUtils.LOGGER.info("Loading dynamic file: " + PropertiesUtils.FILE_DYNAMIC);
		PropertiesUtils.loading(PropertiesUtils.FILE_DYNAMIC, properties);
		PropertiesUtils.convert(to, properties);
		// System Properties override the config files
		PropertiesUtils.convert(to, System.getProperties());
		return to;
	}

	/**
	 * Convert Hashtable to HashMap
	 * 
	 * @param from
	 */
	private static void convert(Map<String, String> to, Properties from) {
		for (Object each : from.keySet()) {
			String key = each.toString();
			String value = from.getProperty(key);
			// Warning: trim
			to.put(key.trim().toLowerCase(), value.trim());
			PropertiesUtils.LOGGER.debug("Loading property key = " + key + " , value = " + value);
		}
	}

	/**
	 * Load the given config into Properties
	 * 
	 * @param file
	 * @param properties
	 */
	private static void loading(String file, Properties properties) {
		try (InputStream input = ResourceUtils.getURL(file).openStream()) {
			properties.load(input);
		} catch (FileNotFoundException fne) {
			PropertiesUtils.LOGGER.info("File [" + file + "] not exists");
		} catch (Throwable throwable) {
			PropertiesUtils.LOGGER.warn(throwable.getMessage(), throwable);
		}
	}

	/**
	 * Merge the remaining entries of Config into Properties
	 * 
	 * @param config
	 * @param current
	 */
	private static void merge2all(Map<String, String> config, Properties current) {
		for (String key : config.keySet()) {
			current.put(key, config.get(key));
			PropertiesUtils.LOGGER.debug("Merge2all: key=" + key + " ,value=" + config.get(key));
		}
	}

	/**
	 * Merge the intersecting entries of Config into Properties
	 * 
	 * @param config
	 * @param current
	 */
	private static void merge2intersection(Map<String, String> config, Properties current) {
		for (Object key : current.keySet()) {
			// Not null: a present key whose value is null is also ignored
			if (config.get(key) != null) {
				// Remove
				current.put(key, config.remove(key));
				PropertiesUtils.LOGGER.debug("Merge2intersection: key=" + key + " ,value=" + current.get(key));
			}
		}
	}

	/**
	 * @param config
	 * @param properties
	 * @param intersection whether this is an intersection or a full merge
	 */
	private static void merge(Map<String, String> config, Properties properties, boolean intersection) {
		if (intersection) {
			PropertiesUtils.merge2all(config, properties);
		} else {
			PropertiesUtils.merge2intersection(config, properties);
		}
	}

	/**
	 * Back up historical config
	 * 
	 * @param files
	 */
	private static void backup(String... files) {
		if (PropertiesUtils.BACKUP) {
			// Backup suffix
			long suffix = System.currentTimeMillis();
			for (String current : files) {
				try {
					Path source = Paths.get(ResourceUtils.getURL(current).getFile());
					Path target = Paths.get(ResourceUtils.getURL(current).getFile() + "." + suffix);
					Files.copy(source, target, new CopyOption[] { StandardCopyOption.REPLACE_EXISTING });
				} catch (Throwable throwable) {
					PropertiesUtils.LOGGER.debug(throwable.getMessage(), throwable);
				}
			}
		}
	}

	/**
	 * Persist the current config to disk
	 * 
	 * @param files
	 */
	private static void update(String... files) {
		if (PropertiesUtils.UPDATE) {
			// Take an in-memory snapshot (avoids concurrent modification during the merge iteration)
			Map<String, String> memory = PropertiesUtils.memory();
			for (int index = 0; index < files.length; index++) {
				String current = files[index];
				// Sorted Properties
				Properties properties = new OrderedProperties();
				// Load historical config from disk
				PropertiesUtils.loading(current, properties);
				// Merge current config into historical config; the last file (index == files.length - 1) uses MergeAll
				PropertiesUtils.merge(memory, properties, index == files.length - 1);
				try (OutputStream output = new FileOutputStream(new File(ResourceUtils.getURL(current).getFile()))) {
					// Write to disk
					properties.store(output, null);
					PropertiesUtils.LOGGER.warn("Update properties file: " + current);
				} catch (Throwable throwable) {
					PropertiesUtils.LOGGER.debug(throwable.getMessage(), throwable);
				}
			}
		}
	}

	public static String get(String key) {
		return PropertiesUtils.get(key, null);
	}

	/**
	 * 1, in-memory snapshot -> 3, default value
	 * 
	 * @param key
	 * @param def
	 * @return
	 */
	public static String get(String key, String def) {
		return StringUtils.defaultString(PropertiesUtils.PROPERTIES.get(key), def);
	}

	/**
	 * Get profile-specific config
	 * 
	 * @param profile
	 * @param key
	 * @return
	 */
	public static String profile(String profile, String key) {
		return PropertiesUtils.profile(profile, key, null);
	}

	public static String profile(String profile, String key, String def) {
		return PropertiesUtils.get(StringUtils.isEmpty(profile) ? key : profile + "." + key, PropertiesUtils.get(key, def));
	}

	public static int get(String key, int def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Integer.valueOf(value) : def;
	}

	public static byte profile(String key, String profile, byte def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Byte.valueOf(value) : def;
	}

	public static byte get(String key, byte def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Byte.valueOf(value) : def;
	}

	public static int profile(String key, String profile, int def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Integer.valueOf(value) : def;
	}

	public static short get(String key, short def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Short.valueOf(value) : def;
	}

	public static short profile(String key, String profile, short def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Short.valueOf(value) : def;
	}

	public static long get(String key, long def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Long.valueOf(value) : def;
	}

	public static long profile(String key, String profile, long def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Long.valueOf(value) : def;
	}

	public static float get(String key, float def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Float.valueOf(value) : def;
	}

	public static float profile(String key, String profile, float def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Float.valueOf(value) : def;
	}

	public static double get(String key, double def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Double.valueOf(value) : def;
	}

	public static double profile(String key, String profile, double def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Double.valueOf(value) : def;
	}

	public static boolean get(String key, boolean def) {
		String value = PropertiesUtils.get(key);
		return value != null ? Boolean.valueOf(value) : def;
	}

	public static boolean profile(String key, String profile, boolean def) {
		String value = PropertiesUtils.profile(key, profile);
		return value != null ? Boolean.valueOf(value) : def;
	}

	/**
	 * Get a snapshot of the current config
	 * @return
	 */
	public static Map<String, String> memory() {
		TreeMap<String, String> memory = new TreeMap<String, String>(String.CASE_INSENSITIVE_ORDER);
		memory.putAll(PropertiesUtils.PROPERTIES);
		return memory;
	}

	/**
	 * Update config
	 * 
	 * @param properties
	 */
	public static void properties(Map<String, String> properties) {
		Map<String, String> replace = new HashMap<String, String>(PropertiesUtils.PROPERTIES);
		replace.putAll(new FormatedMap(properties));
		// Replace
		PropertiesUtils.PROPERTIES = replace;
		// Back up
		PropertiesUtils.backup(PropertiesUtils.FILE_CONFIG, PropertiesUtils.FILE_VERSION, PropertiesUtils.FILE_DYNAMIC);
		// Persist
		PropertiesUtils.update(PropertiesUtils.FILE_CONFIG, PropertiesUtils.FILE_VERSION, PropertiesUtils.FILE_DYNAMIC);
	}

	/**
	 * Trim keys and values
	 * 
	 * @author kim
	 *
	 * 2016-03-09
	 */
	private static class FormatedMap extends HashMap<String, String> {

		private static final long serialVersionUID = 1L;

		private FormatedMap(Map<String, String> properties) {
			for (String key : properties.keySet()) {
				super.put(key.trim().toLowerCase(), properties.get(key).trim());
			}
		}
	}

	/**
	 * Ordered Properties
	 * 
	 * @author kim 2016-01-11
	 */
	private static class OrderedProperties extends Properties {

		private static final long serialVersionUID = -1;

		private final Set<String> delegate = new TreeSet<String>(String.CASE_INSENSITIVE_ORDER);

		public Object put(Object key, Object value) {
			this.delegate.add(key.toString());
			return super.put(key, value);
		}

		@SuppressWarnings("unchecked")
		public Enumeration<Object> keys() {
			return Collections.<Object> enumeration((Set<Object>) (Set<?>) this.delegate);
		}

		@SuppressWarnings("unchecked")
		public Set<Object> keySet() {
			return (Set<Object>) (Set<?>) this.delegate;
		}

		public Set<String> stringPropertyNames() {
			return this.delegate;
		}
	}
}
