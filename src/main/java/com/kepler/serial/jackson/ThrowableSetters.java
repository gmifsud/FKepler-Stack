package com.kepler.serial.jackson;

import java.util.ArrayList;
import java.util.List;

import com.fasterxml.jackson.databind.BeanDescription;
import com.fasterxml.jackson.databind.DeserializationConfig;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.deser.BeanDeserializerModifier;
import com.fasterxml.jackson.databind.introspect.AnnotatedMethod;
import com.fasterxml.jackson.databind.introspect.BeanPropertyDefinition;
import com.fasterxml.jackson.databind.module.SimpleModule;

/**
 * Stops Jackson from opening the package-private Throwable.setCause, which JDK 16+ denies (InaccessibleObjectException).
 *
 * Jackson finds setCause as the setter of "cause" and opens it, then replaces that property with one that calls the public
 * Throwable.initCause (BeanDeserializerFactory.buildThrowableDeserializer). Dropping it first therefore changes neither the JSON nor the
 * decoded exception. Jackson makes that replacement only under the name "cause", so a property that a subclass renames is left alone.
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
		SimpleModule module = new SimpleModule(ThrowableSetters.class.getName());
		module.setDeserializerModifier(new ThrowableSetters());
		return mapper.registerModule(module);
	}

	@Override
	public List<BeanPropertyDefinition> updateProperties(DeserializationConfig config, BeanDescription description, List<BeanPropertyDefinition> properties) {
		// Guard case, not an exception
		if (!Throwable.class.isAssignableFrom(description.getBeanClass())) {
			return properties;
		}
		List<BeanPropertyDefinition> kept = new ArrayList<BeanPropertyDefinition>(properties.size());
		for (BeanPropertyDefinition property : properties) {
			if (!this.replaced(property)) {
				kept.add(property);
			}
		}
		return kept;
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
