package com.kepler.serial.jackson;

import java.util.ArrayList;
import java.util.List;

import com.fasterxml.jackson.core.Version;
import com.fasterxml.jackson.databind.BeanDescription;
import com.fasterxml.jackson.databind.DeserializationConfig;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.deser.BeanDeserializerModifier;
import com.fasterxml.jackson.databind.introspect.AnnotatedMethod;
import com.fasterxml.jackson.databind.introspect.BeanPropertyDefinition;
import com.fasterxml.jackson.databind.module.SimpleModule;
import com.fasterxml.jackson.databind.util.SimpleBeanPropertyDefinition;

/**
 * Stops Jackson older than 2.9 from opening the package-private Throwable.setCause, which JDK 16+ denies (InaccessibleObjectException).
 *
 * Those versions find setCause as the setter of "cause" and open it, then replace that property, in place, with one that calls the public
 * Throwable.initCause (BeanDeserializerFactory.buildThrowableDeserializer). Making the same replacement earlier therefore changes neither
 * the JSON nor the decoded exception. The position matters: an exception written as a JSON array is read in property order. They replace
 * the property only under the name "cause", so one that a subclass renames is left alone.
 *
 * Later versions tolerate the denied access and, from 2.13.5 at the latest, no longer replace the property in place, so they are not modified.
 */
class ThrowableSetters extends BeanDeserializerModifier {

	private static final String PROPERTY = "cause";

	private static final String SETTER = "setCause";

	private ThrowableSetters() {
	}

	/**
	 * Takes and returns ObjectMapper only, so that verifying JacksonSerial does not load Jackson classes when Jackson is absent
	 */
	static ObjectMapper register(ObjectMapper mapper) {
		// Guard case, not an exception
		if (ThrowableSetters.tolerant(mapper.version())) {
			return mapper;
		}
		SimpleModule module = new SimpleModule(ThrowableSetters.class.getName());
		module.setDeserializerModifier(new ThrowableSetters());
		return mapper.registerModule(module);
	}

	/**
	 * 2.9 and later. Version.compareTo is no use here: it compares the group and artifact IDs before the numbers.
	 */
	private static boolean tolerant(Version version) {
		return version.getMajorVersion() > 2 || (version.getMajorVersion() == 2 && version.getMinorVersion() >= 9);
	}

	@Override
	public List<BeanPropertyDefinition> updateProperties(DeserializationConfig config, BeanDescription description, List<BeanPropertyDefinition> properties) {
		// Guard case, not an exception
		if (!Throwable.class.isAssignableFrom(description.getBeanClass())) {
			return properties;
		}
		List<BeanPropertyDefinition> updated = new ArrayList<BeanPropertyDefinition>(properties.size());
		for (BeanPropertyDefinition property : properties) {
			updated.add(this.replaced(property) ? this.initCause(config, description) : property);
		}
		return updated;
	}

	private BeanPropertyDefinition initCause(DeserializationConfig config, BeanDescription description) {
		// Declared as the supertype: SimpleBeanPropertyDefinition.withSimpleName changed its return type in later Jackson versions
		BeanPropertyDefinition property = SimpleBeanPropertyDefinition.construct(config, description.findMethod("initCause", new Class<?>[] { Throwable.class }));
		return property.withSimpleName(ThrowableSetters.PROPERTY);
	}

	/**
	 * Whether Jackson will replace this property with initCause
	 */
	private boolean replaced(BeanPropertyDefinition property) {
		if (!ThrowableSetters.PROPERTY.equals(property.getName()) || !property.hasSetter()) {
			return false;
		}
		AnnotatedMethod setter = property.getSetter();
		return setter.getDeclaringClass() == Throwable.class && ThrowableSetters.SETTER.equals(setter.getName());
	}
}
