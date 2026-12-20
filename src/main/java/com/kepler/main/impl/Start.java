package com.kepler.main.impl;

import java.io.File;
import java.io.IOException;
import java.net.URL;
import java.net.URLClassLoader;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.List;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.context.support.ClassPathXmlApplicationContext;

import com.kepler.config.PropertiesUtils;
import com.kepler.main.Demotion;
import com.kepler.main.Prepare;
import com.kepler.org.apache.commons.lang.StringUtils;

/**
 * @author kim 2015-07-13
 */
public class Start {

	private static final Log LOGGER = LogFactory.getLog(Start.class);

	public static void main(String[] args) throws Exception {
		try {
			// Load Prepare
			Start.prepare();
			ClassPathXmlApplicationContext master = new ClassPathXmlApplicationContext(Start.configs());
			Runtime.getRuntime().addShutdownHook(new Shutdown(master));
			Start.wait(master);
			Start.LOGGER.warn("Service closed ...");
		} catch (Throwable e) {
			Start.LOGGER.fatal(e.getMessage(), e);
			System.exit(1);
		}
	}

	/**
	 * Read configuration files
	 * 
	 * @return
	 * @throws IOException 
	 */
	private static String[] configs() {
		return Start.configs(new String[] {});
	}

	private static String[] configs(String... append) {
		List<String> configs = new ArrayList<String>();
		// Default startup XML
		Start.loading4default(configs);
		// Load specified plugins
		Start.loading4config(configs);
		// Load default plugins
		Start.loading4path(configs);
		Start.LOGGER.warn("Loading configs: " + configs);
		for (String each : append) {
			configs.add(each);
		}
		return configs.toArray(new String[] {});
	}

	/**
	 * Load core configuration
	 * 
	 * @param configs
	 */
	private static void loading4default(List<String> configs) {
		configs.add("classpath:" + System.getProperty("kepler.main", "kepler-runtime.xml"));
	}

	/**
	 * Load specified plugins
	 * 
	 * @param configs
	 */
	private static void loading4config(List<String> configs) {
		for (String plugin : System.getProperty("kepler.plugin.list", "").split(";")) {
			if (StringUtils.isNotEmpty(plugin)) {
				configs.add("classpath:" + plugin);
			}
		}
	}

	/**
	 * Load default plugins @author zhangjiehao
	 * 
	 * @param configs
	 */
	private static void loading4path(List<String> configs) {
		String prefix = System.getProperty("kepler.plugin.prefix", "kepler-plugin-");
		String suffix = System.getProperty("kepler.plugin.suffix", ".xml");
		for (URL url : URLClassLoader.class.cast(Start.class.getClassLoader()).getURLs()) {
			File file = new File(url.getFile());
			// If a directory, scan it (one level only, e.g. WEB-INF)
			if (file.isDirectory()) {
				File[] files = file.listFiles();
				if (files != null) {
					for (File entry : files) {
						if (entry.getName().startsWith(prefix) && entry.getName().endsWith(suffix)) {
							configs.add("classpath:" + entry.getName());
						}
					}
				}
			} else if (file.getName().endsWith(".jar")) {
				// If a JAR, scan it
				try (JarFile jar = new JarFile(file)) {
					Enumeration<JarEntry> entries = jar.entries();
					while (entries.hasMoreElements()) {
						JarEntry entry = entries.nextElement();
						if (entry.getName().startsWith(prefix) && entry.getName().endsWith(suffix)) {
							configs.add("classpath:" + entry.getName());
						}
					}
				} catch (IOException e) {
					Start.LOGGER.error("Failed decompressing the JAR");
				}
			}
		}
	}

	/**
	 * Pre-initialisation
	 *
	 * @throws Exception
	 */
	private static void prepare() throws Exception {
		if (Prepare.CLASS != null) {
			for (String clazz : Prepare.CLASS.split(";")) {
				Prepare.class.cast(Class.forName(clazz).newInstance()).prepare();
			}
		}
	}

	/**
	 * Hold the main thread
	 *
	 * @param context
	 *
	 * @throws InterruptedException
	 */
	private static void wait(ClassPathXmlApplicationContext context) throws InterruptedException {
		synchronized (context) {
			while (context.isActive()) {
				context.wait();
			}
		}
	}

	/**
	 * Shutdowo hook
	 *
	 * @author kim 2016-01-11
	 */
	private static class Shutdown extends Thread {

		private final ClassPathXmlApplicationContext context;

		private Shutdown(ClassPathXmlApplicationContext context) {
			super();
			this.context = context;
		}

		@Override
		public void run() {
			synchronized (this.context) {
				// Service degradation
				this.demote();
				// Close first, then wake up
				this.context.close();
				this.context.notifyAll();
			}
		}

		private void demote() {
			// Wait interval
			int waiting = PropertiesUtils.get(Start.class.getName().toLowerCase() + ".demote_waiting", 500);
			try {
				for (Demotion each : this.context.getBeansOfType(Demotion.class).values()) {
					each.demote();
				}
				Thread.sleep(waiting);
			} catch (Exception e) {
				Start.LOGGER.error(e.getMessage(), e);
			}
		}
	}
}
