package com.kepler.annotation;

import java.lang.annotation.ElementType;
import java.lang.annotation.Inherited;
import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;
import java.lang.annotation.Target;

/**
 * Parameter callback
 * 
 * @author kim 2015-12-27
 */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
@Inherited
public @interface Config {

	public String value();

	/**
	 * Whether to initialise at startup
	 * 
	 * @return
	 */
	public boolean init() default false;
}
