package com.kepler.testing;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;

/**
 * Keeps behavioural test IDs stable and catalogued. Every test whose display name starts with an ID must use a unique, well-formed
 * ID, and the set of IDs in code must equal the set catalogued in docs/testing.md (retired IDs are listed there separately and must
 * not reappear in code).
 */
class TestIdCatalogueTest {

	private static final Pattern ID_IN_NAME = Pattern.compile("^([A-Z]+-\\d+)\\b");

	private static final Pattern WELL_FORMED = Pattern.compile("^[A-Z]+-\\d{3}$");

	private static final Pattern CATALOGUE_ROW = Pattern.compile("^\\|\\s*`([A-Z]+-\\d+)`\\s*\\|.*\\|\\s*(Active|Retired)\\s*\\|\\s*$");

	private static final Path CLASSES = Paths.get("target", "test-classes");

	private static final Path CATALOGUE = Paths.get("docs", "testing.md");

	private static Map<String, List<String>> idsInCode() throws IOException, ClassNotFoundException {
		Map<String, List<String>> ids = new TreeMap<String, List<String>>();
		List<Path> classes;
		try (Stream<Path> files = Files.walk(TestIdCatalogueTest.CLASSES)) {
			classes = files.filter(path -> path.toString().endsWith(".class") && !path.getFileName().toString().contains("$")).collect(Collectors.toList());
		}
		for (Path file : classes) {
			String name = TestIdCatalogueTest.CLASSES.relativize(file).toString().replace(file.getFileSystem().getSeparator(), ".").replaceAll("\\.class$", "");
			// Load without initialising: a test class's static set-up must not decide whether the catalogue check passes
			for (Method method : Class.forName(name, false, TestIdCatalogueTest.class.getClassLoader()).getDeclaredMethods()) {
				DisplayName display = method.getAnnotation(DisplayName.class);
				Matcher matcher = display != null ? TestIdCatalogueTest.ID_IN_NAME.matcher(display.value()) : null;
				if (matcher != null && matcher.find()) {
					ids.computeIfAbsent(matcher.group(1), key -> new ArrayList<String>()).add(name + "#" + method.getName());
				}
			}
		}
		return ids;
	}

	private static Map<String, String> catalogue() throws IOException {
		Map<String, String> rows = new TreeMap<String, String>();
		for (String line : Files.readAllLines(TestIdCatalogueTest.CATALOGUE, StandardCharsets.UTF_8)) {
			Matcher matcher = TestIdCatalogueTest.CATALOGUE_ROW.matcher(line.trim());
			if (matcher.matches()) {
				assertTrue(rows.put(matcher.group(1), matcher.group(2)) == null, "ID catalogued twice: " + matcher.group(1));
			}
		}
		return rows;
	}

	@Test
	@DisplayName("Test IDs in code are unique, well formed, and match the active entries in docs/testing.md")
	void catalogueMatchesCode() throws Exception {
		Map<String, List<String>> code = TestIdCatalogueTest.idsInCode();
		Map<String, String> catalogue = TestIdCatalogueTest.catalogue();
		assertTrue(!code.isEmpty(), "no test IDs found under " + TestIdCatalogueTest.CLASSES.toAbsolutePath());

		for (Map.Entry<String, List<String>> each : code.entrySet()) {
			assertTrue(TestIdCatalogueTest.WELL_FORMED.matcher(each.getKey()).matches(), "malformed test ID " + each.getKey() + " at " + each.getValue());
			assertEquals(1, each.getValue().size(), "test ID " + each.getKey() + " used more than once: " + each.getValue());
			assertTrue(!"Retired".equals(catalogue.get(each.getKey())), "retired test ID reused: " + each.getKey() + " at " + each.getValue());
		}
		TreeSet<String> active = new TreeSet<String>();
		for (Map.Entry<String, String> each : catalogue.entrySet()) {
			if ("Active".equals(each.getValue())) {
				active.add(each.getKey());
			}
		}
		assertEquals(active, new TreeSet<String>(code.keySet()), "active IDs in docs/testing.md differ from the IDs in code");
	}
}
