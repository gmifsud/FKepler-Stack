package com.kepler.extension.impl;

import java.util.List;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.BeansException;
import org.springframework.beans.factory.config.BeanPostProcessor;

import com.kepler.KeplerValidateException;
import com.kepler.advised.AdvisedFinder;
import com.kepler.extension.Extension;

/**
 * @author kim 2015-07-14
 */
public class Extensions implements BeanPostProcessor {

	private static final Log LOGGER = LogFactory.getLog(Extensions.class);

	private final List<Extension> extensions;

	public Extensions(List<Extension> extensions) {
		super();
		this.extensions = extensions;
	}

	@Override
	public Object postProcessBeforeInitialization(Object bean, String beanName) throws BeansException {
		return bean;
	}

	@Override
	// Warning: Beans built by a FactryBean that are never referenced will not trigger PostProcessAfterInitialization
	public Object postProcessAfterInitialization(Object bean, String beanName) throws BeansException {
		for (Extension each : this.extensions) {
			// Iterate registered extension points; install on the Bean if needed (an Extension does not install itself)
			if (each.interested().isAssignableFrom(AdvisedFinder.get(bean)) && !this.same(bean, each)) {
				each.install(bean);
				Extensions.LOGGER.debug(each + " installed " + bean + " ... ");
			}
		}
		return bean;
	}

	/**
	 * An extension point must not install itself
	 * 
	 * @param bean
	 * @param each
	 * @return
	 */
	private boolean same(Object bean, Extension each) {
		try {
			return AdvisedFinder.actual4object(bean) == each;
		} catch (Throwable throwable) {
			Extensions.LOGGER.error(throwable.getMessage(), throwable);
			throw new KeplerValidateException(throwable);
		}
	}
}
