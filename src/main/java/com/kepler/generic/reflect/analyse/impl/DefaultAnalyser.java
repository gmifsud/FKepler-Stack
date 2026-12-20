package com.kepler.generic.reflect.analyse.impl;

import java.lang.annotation.Annotation;
import java.lang.reflect.Method;
import java.lang.reflect.ParameterizedType;
import java.lang.reflect.Type;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.core.annotation.AnnotationUtils;

import com.kepler.advised.AdvisedFinder;
import com.kepler.annotation.Generic;
import com.kepler.annotation.GenericElement;
import com.kepler.annotation.GenericParam;
import com.kepler.annotation.GenericReturn;
import com.kepler.config.PropertiesUtils;
import com.kepler.generic.reflect.analyse.Fields;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.generic.reflect.analyse.FieldsFilter;
import com.kepler.generic.reflect.convert.Convertor;
import com.kepler.generic.reflect.convert.ConvertorSelector;
import com.kepler.org.apache.commons.lang.builder.ToStringBuilder;
import com.kepler.org.apache.commons.lang.reflect.MethodUtils;
import com.kepler.service.Exported;
import com.kepler.service.Imported;
import com.kepler.service.Service;

/**
 * @author KimShen
 *
 */
/**
 * @author KimShen
 *
 */
public class DefaultAnalyser implements Exported, Imported, FieldsAnalyser {

	/**
	 * Whether to analyse all interfaces automatically
	 */
	private static final boolean AUTOMATIC = PropertiesUtils.get(DefaultAnalyser.class.getName().toLowerCase() + ".automatic", false);

	/**
	 * Whether generic invocation is enabled
	 */
	private static final boolean ENABLED = PropertiesUtils.get(DefaultAnalyser.class.getName().toLowerCase() + ".enabled", true);

	private static final Log LOGGER = LogFactory.getLog(DefaultAnalyser.class);

	/**
	 * Default extension (empty)
	 */
	public static final Class<?>[] EMPTY = new Class<?>[] {};

	private final Map<Extension, Fields> extensions = new HashMap<Extension, Fields>();

	private final Map<Method, Fields[]> methods = new HashMap<Method, Fields[]>();

	private final ConvertorSelector selector;

	private final FieldsFilter filter;

	public DefaultAnalyser(ConvertorSelector selector, FieldsFilter filter) {
		super();
		this.selector = selector;
		this.filter = filter;
	}

	private void uninstall(Service service) {
		this.extensions.remove(service);
		this.methods.remove(service);

	}

	@Override
	public void export(Service service, Object instance) throws Exception {
		if (DefaultAnalyser.ENABLED) {
			// Analyse interfaces and implementation classes
			this.install4interface(this.extensions, this.methods, service, instance);
			this.install4instance(this.extensions, this.methods, instance);
		}
	}

	public void logout(Service service) throws Exception {
		this.uninstall(service);
	}

	@Override
	public void subscribe(Service service) throws Exception {
		if (DefaultAnalyser.ENABLED) {
			try {
				for (Method method : Class.forName(service.service()).getMethods()) {
					if (void.class.equals(method.getReturnType())) {
						continue;
					}
					GenericReturn generic = method.getAnnotation(GenericReturn.class);
					this.methods.put(method, new Fields[] { this.set(this.extensions, method.getReturnType(), generic != null ? generic.value() : this.extension(method.getReturnType(), method.getGenericReturnType())) });
					DefaultAnalyser.LOGGER.info("[analyse-completed][method=" + method + "]");
				}
			} catch (ClassNotFoundException | NoClassDefFoundError e) {
				DefaultAnalyser.LOGGER.info("Class not found: " + service);
			}
		}
	}

	@Override
	public void unsubscribe(Service service) throws Exception {
		this.uninstall(service);
	}

	/**
	 * Analyse the interface
	 * 
	 * @param service
	 * @param instance
	 * @throws ClassNotFoundException
	 */
	private void install4interface(Map<Extension, Fields> extensions, Map<Method, Fields[]> methods, Service service, Object instance) throws Exception {
		try {
			for (Method method_interface : Class.forName(service.service()).getMethods()) {
				// Look up the implementation's method from the interface method and try to analyse it automatically
				Method proxy_before = MethodUtils.getAccessibleMethod(AdvisedFinder.get(instance), method_interface.getName(), method_interface.getParameterTypes());
				Method proxy_after = MethodUtils.getAccessibleMethod(instance.getClass(), method_interface.getName(), method_interface.getParameterTypes());
				this.install(extensions, methods, proxy_after, proxy_before, DefaultAnalyser.AUTOMATIC);
			}
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			DefaultAnalyser.LOGGER.info("Class not found: " + service);
		}
	}

	/**
	 * Analyse the implementation class
	 * 
	 * @param instance
	 * @throws Exception
	 */
	private void install4instance(Map<Extension, Fields> extensions, Map<Method, Fields[]> methods, Object instance) throws Exception {
		// Get the actual methods (post-proxy) and analyse them
		for (Method method : AdvisedFinder.get(instance).getMethods()) {
			// Automatic analysis disabled
			this.install(extensions, methods, method, method, false);
		}
	}

	/**
	 * Analyse a method
	 * 
	 * @param proxy	 proxy method (after proxying)
	 * @parma acutal actual method (before proxying)
	 * @param generic generic marker
	 */
	private void install(Map<Extension, Fields> extensions, Map<Method, Fields[]> methods, Method proxy, Method actual, boolean automatic) {
		// 1, method exists
		// 2, not yet analysed
		// 3, without @Generic, continue only if automatic analysis is allowed; with @Generic, continue only if it is True
		if (actual != null && !methods.containsKey(actual)) {
			Generic generic = AnnotationUtils.findAnnotation(actual, Generic.class);
			if (generic == null ? automatic : generic.value()) {
				Fields[] fields = new Fields[actual.getParameterTypes().length];
				for (int index = 0; index < actual.getParameterTypes().length; index++) {
					List<Class<?>> annotation_param = this.extension4param(actual.getParameterAnnotations()[index]);
					// Analyse the parameter, passing extension info (Annotation takes precedence)
					fields[index] = this.set(extensions, actual.getParameterTypes()[index], !annotation_param.isEmpty() ? annotation_param.toArray(new Class<?>[] {}) : this.extension(actual.getParameterTypes()[index], actual.getGenericParameterTypes()[index]));
				}
				// Put into the Method cache
				methods.put(proxy, fields);
				DefaultAnalyser.LOGGER.info("[install-completed][method=" + actual + "]");
			}
		}
	}

	/**
	 * Iterate over parameter Annotations to get the Generic attributes
	 * 
	 * @param method_service
	 * @param index
	 * @return
	 */
	private List<Class<?>> extension4param(Annotation[] annotations) {
		List<Class<?>> extensions = new ArrayList<Class<?>>();
		for (Annotation each : annotations) {
			// For Spring, IsAssignableFrom must be used
			if (GenericParam.class.isAssignableFrom(each.getClass())) {
				for (Class<?> clazz : GenericParam.class.cast(each).value()) {
					extensions.add(clazz);
				}
			}
		}
		return extensions;
	}

	private Fields set(Map<Extension, Fields> extensions, Class<?> clazz) {
		return this.set(extensions, clazz, DefaultAnalyser.EMPTY);
	}

	private Fields set(Map<Extension, Fields> extensions, Class<?> clazz, Class<?>[] extension) {
		// Recurse, trying to analyse the extensions
		for (Class<?> each : extension) {
			this.set(extensions, each);
		}
		// Build the Key
		Extension actual = new Extension(clazz, extension);
		// Guard case, if already present get and return it
		if (extensions.containsKey(actual)) {
			return extensions.get(actual);
		}
		// Analyse as ObjectFields (meets the Object criteria)
		if (!this.filter.filter(actual.clazz())) {
			ObjectFields fields = new ObjectFields(actual.clazz(), extension);
			// Cache first, then analyse (ObjectFields analysis recurses)
			extensions.put(actual, fields);
			DefaultAnalyser.LOGGER.info("[analyse-fields][object=" + actual + "]");
			return fields.fields(extensions);
		} else {
			// Analyse as DefaultFields
			Fields fields = new DefaultFields(this.selector.select(clazz), actual);
			extensions.put(actual, fields);
			DefaultAnalyser.LOGGER.info("[analyse-fields][default]=" + actual + "]");
			return fields;
		}
	}

	public Fields get(Class<?> clazz) {
		return this.get(clazz, DefaultAnalyser.EMPTY);
	}

	public Fields[] get(Method method) {
		return this.methods.get(method);
	}

	public Fields get(Class<?> clazz, Class<?>[] extension) {
		return this.extensions.get(new Extension(clazz, extension));
	}

	/**
	 * Whether the property value is compatible
	 * 
	 * @param value
	 * @return
	 */
	private boolean assignable(Object value, Class<?> clazz) {
		// Guard case
		if (value == null) {
			return true;
		}
		// Property is compatible and is not a Collection, Map or array (these need extra checks)
		return clazz.isAssignableFrom(value.getClass()) && !Collection.class.isAssignableFrom(value.getClass()) && !Map.class.isAssignableFrom(value.getClass()) && !clazz.isArray();
	}

	/**
	 * Get the parameter's extension
	 * 
	 * @param clazz parameter type
	 * @param generic parameter generic type
	 * @return
	 */
	private Class<?>[] extension(Class<?> clazz, Type generic) {
		// Guard case1, array
		if (clazz.isArray()) {
			return new Class<?>[] { clazz.getComponentType() };
		}
		// Guard case2, collection/Map
		if (ParameterizedType.class.isAssignableFrom(generic.getClass())) {
			List<Class<?>> extension = new ArrayList<Class<?>>();
			ParameterizedType param = ParameterizedType.class.cast(generic);
			for (Type each : param.getActualTypeArguments()) {
				extension.add((each instanceof Class) ? Class.class.cast(each) : Object.class);
			}
			return extension.toArray(new Class[] {});
		}
		// Neither array nor collection/Map: use the empty extension
		return DefaultAnalyser.EMPTY;
	}

	/**
	 * Type and extension
	 * 
	 * @author KimShen
	 *
	 */
	private class Extension {

		private Class<?>[] extension;

		private Class<?> clazz;

		private Extension() {
		}

		/**
		 * Standard constructor
		 * 
		 * @param clazz
		 * @param extension
		 */
		private Extension(Class<?> clazz, Class<?>[] extension) {
			this.extension = extension;
			this.clazz = clazz;
		}

		public Class<?>[] extension() {
			return this.extension;
		}

		public Class<?> clazz() {
			return this.clazz;
		}

		public int hashCode() {
			int hash = 0;
			hash = hash ^ this.clazz.hashCode();
			for (Class<?> each : this.extension) {
				hash = hash ^ each.hashCode();
			}
			return hash;
		}

		public boolean equals(Object ob) {
			// Guard case1, null
			if (ob == null) {
				return false;
			}
			Extension target = Extension.class.cast(ob);
			// Guard case2, type differs
			if (!this.clazz.equals(target.clazz)) {
				return false;
			}
			// Guard case3, extension lengths differ
			if (this.extension.length != target.extension.length) {
				return false;
			}
			// Guard case3, extension types differ
			for (int index = 0; index < this.extension.length; index++) {
				if (!this.extension[index].equals(target.extension[index])) {
					return false;
				}
			}
			return true;
		}

		public String toString() {
			return "[class=" + this.clazz + "][extension=" + Arrays.toString(this.extension) + "]";
		}
	}

	/**
	 * Fields for custom objects
	 * 
	 * @author KimShen
	 *
	 */
	private class ObjectFields implements Fields {

		private static final String PREFIX_SET = "set";

		private static final String PREFIX_GET = "get";

		/**
		 * Set operations bound to the Class
		 */
		private final List<ObjectFieldSetter> setters = new ArrayList<ObjectFieldSetter>();

		private final Class<?>[] extension;

		private final Class<?> clazz;

		/**
		 * @param clazz target Class
		 * @param extension extension info
		 * @param analyser analyser, used for callbacks
		 * @param selector converter
		 */
		private ObjectFields(Class<?> clazz, Class<?>[] extension) {
			super();
			this.extension = extension;
			this.clazz = clazz;
		}

		/**
		 * Initialise the property set
		 * 
		 * @return
		 */
		public ObjectFields fields(Map<Extension, Fields> extensions) {
			// Analyse all set methods
			for (Method method : this.clazz.getMethods()) {
				if (this.allowed(method)) {
					// Generic from Set/Get
					GenericElement element = this.annotation(this.clazz, method);
					// Get extension info (Generic takes precedence)
					Class<?>[] extension = element != null ? element.value() : DefaultAnalyser.this.extension(method.getParameterTypes()[0], method.getGenericParameterTypes()[0]);
					// Method abbreviation
					String abbr = method.getName().replaceFirst(ObjectFields.PREFIX_SET, "");
					// Add the setter
					this.setters.add(new ObjectFieldSetter(String.valueOf(abbr.toCharArray()[0]).toLowerCase() + abbr.substring(1, abbr.length()), method, extension, DefaultAnalyser.this.selector.select(method.getParameterTypes()[0])));
					// Try to recursively analyse the method parameter and its extension
					DefaultAnalyser.this.set(extensions, method.getParameterTypes()[0], extension);
				}
			}
			return this;
		}

		/**
		 * Whether the given method needs to be parsed
		 * 
		 * @param method
		 * @return
		 */
		private boolean allowed(Method method) {
			// public void set(x)
			boolean allowed = method.getName().startsWith(ObjectFields.PREFIX_SET) && method.getReturnType().equals(void.class) && method.getParameterTypes().length == 1;
			if (!allowed) {
				DefaultAnalyser.LOGGER.debug("Method: " + method + " will be filtered");
			}
			return allowed;
		}

		/**
		 * Get the Generic annotation from the Set/Get method
		 * 
		 * @param clazz
		 * @param method Set method
		 * @return
		 */
		private GenericElement annotation(Class<?> clazz, Method method) {
			GenericElement element = AnnotationUtils.findAnnotation(method, GenericElement.class);
			if (element != null) {
				return element;
			}
			// Try to get the getter
			Method getter = MethodUtils.getAccessibleMethod(clazz, method.getName().replaceFirst(ObjectFields.PREFIX_SET, ObjectFields.PREFIX_GET), new Class<?>[] {});
			return getter != null ? AnnotationUtils.findAnnotation(getter, GenericElement.class) : null;
		}

		@Override
		@SuppressWarnings("unchecked")
		public Object actual(Object source) throws Exception {
			// Return as-is if it cannot be parsed as a Map
			if (!Map.class.isAssignableFrom(source.getClass())) {
				return source;
			}
			// Object data source must be a Map
			Map<String, Object> source_actual = Map.class.cast(source);
			// If an extension exists, use it to create the object
			Object bean = this.extension.length != 0 ? this.extension[0].newInstance() : this.clazz.newInstance();
			// Iterate over all Setters and assign values
			for (ObjectFieldSetter setter : this.setters) {
				setter.invoke(bean, source_actual.get(setter.abbr()));
			}
			return bean;
		}

		public String toString() {
			return ToStringBuilder.reflectionToString(this);
		}

		/**
		 * Property writer
		 * 
		 * @author KimShen
		 *
		 */
		private class ObjectFieldSetter {

			/**
			 * Extension properties
			 */
			private final Class<?>[] extension;

			/**
			 * Converter
			 */
			private final Convertor convertor;

			/**
			 * Actual class
			 */
			private final Class<?> clazz;

			/**
			 * Set method
			 */
			private final String setter;

			/**
			 * Set method abbreviation
			 */
			private final String abbr;

			/**
			 * @param abbr
			 * @param setter 
			 * @param convertor converter
			 * @param extension extension info
			 */
			private ObjectFieldSetter(String abbr, Method setter, Class<?>[] extension, Convertor convertor) {
				super();
				this.abbr = abbr;
				this.extension = extension;
				this.convertor = convertor;
				this.setter = setter.getName();
				this.clazz = setter.getParameterTypes()[0];
			}

			/**
			 * Get the method abbreviation
			 * 
			 * @return
			 */
			public String abbr() {
				return this.abbr;
			}

			/**
			 * Actually write the property
			 * 
			 * @param ob target Bean
			 * @param value target value
			 * @throws Exception
			 */
			public void invoke(Object ob, Object value) throws Exception {
				Object actual = DefaultAnalyser.this.assignable(value, this.clazz) ? value : this.convertor.convert(value, this.clazz, this.extension, DefaultAnalyser.this);
				// Set only not null
				if (actual != null) {
					// Write after conversion
					MethodUtils.invokeMethod(ob, this.setter, actual);
				}
			}

			public String toString() {
				return ToStringBuilder.reflectionToString(this);
			}
		}
	}

	/**
	 * Fields for non-custom objects: List, Set, Map
	 * 
	 * @author KimShen
	 *
	 */
	private class DefaultFields implements Fields {

		private final Convertor convertor;

		private final Extension extension;

		private DefaultFields(Convertor convertor, Extension extension) {
			super();
			this.extension = extension;
			this.convertor = convertor;
		}

		@Override
		public Object actual(Object source) throws Exception {
			return DefaultAnalyser.this.assignable(source, this.extension.clazz()) ? source : this.convertor.convert(source, this.extension.clazz(), this.extension.extension(), DefaultAnalyser.this);
		}

		public String toString() {
			return ToStringBuilder.reflectionToString(this);
		}
	}
}
