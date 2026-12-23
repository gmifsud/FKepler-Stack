package com.kepler.serial.jackson;

import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;

import com.fasterxml.jackson.core.Version;
import com.fasterxml.jackson.databind.Module;
import com.fasterxml.jackson.databind.ObjectMapper;

/**
 * Which Jackson versions get the modifier. What it does to an exception is covered at the frame boundary (CODEC-008 to CODEC-013).
 */
class ThrowableSettersTest {

	private static final class VersionedMapper extends ObjectMapper {

		private static final long serialVersionUID = 1L;

		private final Version version;

		private boolean modified;

		private VersionedMapper(int major, int minor, int patch) {
			this.version = new Version(major, minor, patch, null, "com.fasterxml.jackson.core", "jackson-databind");
		}

		@Override
		public Version version() {
			return this.version;
		}

		@Override
		public ObjectMapper registerModule(Module module) {
			this.modified = true;
			return super.registerModule(module);
		}
	}

	private static boolean modified(int major, int minor, int patch) {
		VersionedMapper mapper = new VersionedMapper(major, minor, patch);
		ThrowableSetters.register(mapper);
		return mapper.modified;
	}

	@Test
	@DisplayName("CODEC-014: only Jackson older than 2.9 is modified; later versions decode exceptions as stock Jackson does")
	void onlyOldJacksonIsModified() {
		assertTrue(ThrowableSettersTest.modified(2, 4, 2));
		assertTrue(ThrowableSettersTest.modified(2, 8, 11));
		assertFalse(ThrowableSettersTest.modified(2, 9, 0));
		assertFalse(ThrowableSettersTest.modified(2, 18, 2));
	}
}
