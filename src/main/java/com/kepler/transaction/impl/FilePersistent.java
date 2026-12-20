package com.kepler.transaction.impl;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerPersistentException;
import com.kepler.config.PropertiesUtils;
import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.serial.Serials;
import com.kepler.transaction.Persistent;
import com.kepler.transaction.Request;

/**
 * @author KimShen
 *
 */
public class FilePersistent implements Persistent {

	public static final String NAME = "file";

	/**
	 * Persistence file prefix
	 */
	private static final String PREFIX = PropertiesUtils.get(FilePersistent.class.getName().toLowerCase() + ".prefix", "persistent_");

	/**
	 * Limit on the number of tasks restored (prevents OOM)
	 */
	private static final int MAX = PropertiesUtils.get(FilePersistent.class.getName().toLowerCase() + ".max", Integer.MAX_VALUE);

	/**
	 * Read/write buffer
	 */
	private static final int BUFFER = PropertiesUtils.get(FilePersistent.class.getName().toLowerCase() + ".buffer", 500);

	/**
	 * Default maximum timeout
	 */
	private static final String DIR = PropertiesUtils.get(FilePersistent.class.getName().toLowerCase() + ".dir", null);

	private static final Log LOGGER = LogFactory.getLog(FilePersistent.class);

	private final Serials serials;

	public FilePersistent(Serials serials) {
		super();
		this.serials = serials;
	}

	public String name() {
		return FilePersistent.NAME;
	}

	/**
	 * Locate the file
	 * 
	 * @param uuid transaction ID
	 * @return
	 */
	private File location(String uuid) {
		File location = StringUtils.isEmpty(FilePersistent.DIR) ? new File(FilePersistent.PREFIX + uuid) : new File(FilePersistent.DIR, FilePersistent.PREFIX + uuid);
		FilePersistent.LOGGER.debug("Location: " + location);
		return location;
	}

	@Override
	public void persist(Request request) throws KeplerPersistentException {
		// Serialise to disk
		try (FileOutputStream stream = new FileOutputStream(this.location(request.uuid()))) {
			// Serialise with the default serialisation strategy
			this.serials.def4output().output(request, Request.class, stream, FilePersistent.BUFFER);
		} catch (Exception e) {
			throw new KeplerPersistentException(e);
		}
	}

	public void release(String uuid) throws KeplerPersistentException {
		File file = this.location(uuid);
		// Delete the file if it exists
		if (file.exists()) {
			file.delete();
		}
	}

	@Override
	public List<Request> list() {
		List<Request> requests = new ArrayList<Request>();
		File[] files = new File(StringUtils.isEmpty(FilePersistent.DIR) ? "." : FilePersistent.DIR).listFiles();
		if (files != null) {
			// Iterate over requests not yet deleted
			for (File each : files) {
				if (each.isFile() && each.getName().startsWith(FilePersistent.PREFIX)) {
					this.restore(requests, each);
				}
			}
		}
		return requests;
	}

	/**
	 * Restore requests
	 * 
	 * @param requests
	 * @param each
	 */
	private void restore(List<Request> requests, File each) {
		try (InputStream input = new FileInputStream(each)) {
			// Load if the restored count has not reached the threshold
			if (requests.size() <= FilePersistent.MAX) {
				// Deserialise with the default serialisation strategy
				requests.add(this.serials.def4input().input(input, FilePersistent.BUFFER, Request.class));
			} else {
				FilePersistent.LOGGER.warn("Too many restored requests (" + FilePersistent.MAX + ") ... ");
			}
		} catch (Throwable e) {
			FilePersistent.LOGGER.error(e.getMessage(), e);
		}
	}
}
