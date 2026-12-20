package com.kepler.boot;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Map;

import org.springframework.context.ApplicationContextInitializer;
import org.springframework.context.ConfigurableApplicationContext;
import org.springframework.core.env.EnumerablePropertySource;
import org.springframework.core.env.PropertySource;

import com.kepler.config.PropertiesUtils;

/**
 * @author Sulong
 *
 */
public class KeplerBoot implements ApplicationContextInitializer<ConfigurableApplicationContext> {

	public static final KeplerBoot INSTANCE = new KeplerBoot();

	@Override
	public void initialize(ConfigurableApplicationContext context) {
		Iterator<PropertySource<?>> sources = context.getEnvironment().getPropertySources().iterator();
		List<PropertySource<?>> copies = new ArrayList<PropertySource<?>>();
		while (sources.hasNext()) {
			copies.add(sources.next());
		}
		Map<String, String> properties = new HashMap<String, String>();
		/**
		 * Iterate in reverse so that earlier PropertySources in the list override same-named properties in later ones.
		 */
		for (int i = copies.size() - 1; i >= 0; i--) {
			PropertySource<?> source = copies.get(i);
			/**
			 * Non-EnumerablePropertySource sources cannot list their property names in advance, so they cannot be read
			 */
			if (!(source instanceof EnumerablePropertySource)) {
				continue;
			}
			EnumerablePropertySource<?> enumerable = (EnumerablePropertySource<?>) source;
			if (enumerable.getPropertyNames() == null) {
				continue;
			}
			for (String property : enumerable.getPropertyNames()) {
				if (!enumerable.containsProperty(property)) {
					continue;
				}
				properties.put(property, String.valueOf(enumerable.getProperty(property)));
			}
		}
		PropertiesUtils.properties(properties);
	}
}
