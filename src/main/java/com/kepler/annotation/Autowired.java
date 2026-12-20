package com.kepler.annotation;

import java.lang.annotation.ElementType;
import java.lang.annotation.Inherited;
import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;
import java.lang.annotation.Target;

/**
 * Whether to export automatically
 * 
 * @author kim
 *
 * 2016-02-18
 */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
@Inherited
public @interface Autowired {

	public String catalog() default "";

	/**
	 * Profile logical name
	 * 
	 * @return
	 */
	public String profile() default "";

	/**
	 * Actual exported version, overrides @Service. Supports multiple versions
	 * 
	 * @return
	 */
	public String[] version() default "";

	public String[] aliases() default "";
}
