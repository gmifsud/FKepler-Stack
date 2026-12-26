import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.lang.annotation.Annotation;
import java.lang.reflect.Field;
import java.lang.reflect.GenericArrayType;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.lang.reflect.ParameterizedType;
import java.lang.reflect.Type;
import java.lang.reflect.TypeVariable;
import java.lang.reflect.WildcardType;
import java.nio.charset.Charset;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Deque;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.concurrent.Future;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;

/**
 * Writes what a Java contract sends: operations, the fields of every class, and the members of every enum. Kepler.ContractCheck compares it
 * with a .NET contract. Needs only a JDK (8 or later), and runs no code of the contract.
 *
 * <pre>
 * java -cp "contract.jar;kepler-annotation.jar" ContractText.java orders.contract com.acme.OrderService    JDK 11 or later, ":" instead of ";" on Linux
 * </pre>
 *
 * After the file come the service interfaces, and classes that nothing mentions but providers send. Subclasses and implementations are found if
 * they are in the same jar file or directory as one of these.
 */
public class ContractText {

	private static final String SERVICE = "com.kepler.annotation.Service";

	private final ClassLoader loader = ClassLoader.getSystemClassLoader();

	/** What was found, by name: the lines for each. */
	private final Map<String, List<String>> services = new TreeMap<String, List<String>>();

	private final Map<String, List<String>> types = new TreeMap<String, List<String>>();

	private final Map<String, Class<?>> found = new HashMap<String, Class<?>>();

	private final Deque<Class<?>> open = new ArrayDeque<Class<?>>();

	private final Set<String> skipped = new TreeSet<String>();

	public static void main(String[] args) throws Exception {
		if (args.length < 2) {
			System.err.println("Usage: ContractText <file to write> <service interface or class> ...");
			System.exit(2);
		}
		new ContractText().write(args[0], args);
	}

	private void write(String file, String[] args) throws Exception {
		List<Class<?>> named = new ArrayList<Class<?>>();
		for (int index = 1; index < args.length; index++) {
			Class<?> each = this.load(args[index]);
			named.add(each);
			Annotation service = each.isInterface() ? this.service(each) : null;
			if (service != null) {
				this.service(each, service);
			} else if (each.isInterface()) {
				throw new IllegalArgumentException(each.getName() + " has no @Service");
			} else {
				this.type(each);
			}
		}
		List<Class<?>> beside = this.beside(named);
		do {
			while (!this.open.isEmpty()) {
				Class<?> each = this.open.remove();
				try {
					this.describe(each);
				} catch (LinkageError failure) {
					throw this.incomplete(each, failure);
				} catch (TypeNotPresentException failure) {
					throw this.incomplete(each, failure);
				}
			}
			this.subclasses(beside);
		} while (!this.open.isEmpty());

		// The same bytes on every system
		Writer writer = new OutputStreamWriter(new FileOutputStream(file), Charset.forName("UTF-8"));
		try {
			writer.write("# Written by ContractText.java\n");
			for (Map<String, List<String>> part : java.util.Arrays.asList(this.services, this.types)) {
				for (List<String> lines : part.values()) {
					for (String line : lines) {
						writer.write(line + "\n");
					}
				}
			}
		} finally {
			writer.close();
		}
	}

	/** The contract needs this one, so it cannot be skipped. */
	private IllegalStateException incomplete(Class<?> each, Throwable failure) {
		return new IllegalStateException("Cannot read " + each.getName() + ", because something is missing on the class path", failure);
	}

	/** Without running its static initialiser. */
	private Class<?> load(String name) throws ClassNotFoundException {
		return Class.forName(name, false, this.loader);
	}

	/** Its own, or that of an interface that it extends. Java ignores an annotation whose class is missing, so that is an error here. */
	private Annotation service(Class<?> each) throws ClassNotFoundException {
		Annotation service = each.getAnnotation(this.load(SERVICE).asSubclass(Annotation.class));
		for (Class<?> parent : each.getInterfaces()) {
			service = service != null ? service : this.service(parent);
		}
		return service;
	}

	private void service(Class<?> each, Annotation service) throws Exception {
		String version = (String) service.annotationType().getMethod("version").invoke(service);
		String catalog = (String) service.annotationType().getMethod("catalog").invoke(service);
		// Sorted, because the order of reflection can differ from one run to the next
		Set<String> operations = new TreeSet<String>();
		for (Method method : each.getMethods()) {
			if (Modifier.isStatic(method.getModifiers()) || method.isBridge()) {
				continue;
			}
			StringBuilder line = new StringBuilder("  ").append(method.getName()).append("(");
			String separator = "";
			for (Type parameter : method.getGenericParameterTypes()) {
				line.append(separator).append(this.type(parameter));
				separator = ", ";
			}
			line.append("): ").append(this.type(method.getGenericReturnType()));
			Set<String> faults = new TreeSet<String>();
			for (Class<?> fault : method.getExceptionTypes()) {
				faults.add(this.type(fault));
			}
			separator = " throws ";
			for (String fault : faults) {
				line.append(separator).append(fault);
				separator = ", ";
			}
			operations.add(line.toString());
		}
		List<String> lines = new ArrayList<String>();
		lines.add(("service " + each.getName() + " " + version + " " + catalog).trim());
		lines.addAll(operations);
		this.services.put(each.getName(), lines);
	}

	/** Describes a type, and remembers the classes in it for later. A question mark stands for any type. */
	private String type(Type type) {
		if (type instanceof GenericArrayType) {
			return this.type(((GenericArrayType) type).getGenericComponentType()) + "[]";
		}
		if (type instanceof WildcardType) {
			Type bound = ((WildcardType) type).getUpperBounds()[0];
			return bound == Object.class ? "?" : this.type(bound);
		}
		if (type instanceof TypeVariable) {
			return "?";
		}
		Type[] arguments = {};
		Class<?> each;
		if (type instanceof ParameterizedType) {
			arguments = ((ParameterizedType) type).getActualTypeArguments();
			each = (Class<?>) ((ParameterizedType) type).getRawType();
		} else {
			each = (Class<?>) type;
		}
		if (each == Void.class) {
			return "void";
		}
		if (each.isArray()) {
			return this.type(each.getComponentType()) + "[]";
		}
		if (Future.class.isAssignableFrom(each)) {
			// A provider waits for it, and sends what is in it
			return this.argument(arguments, 1, 0);
		}
		if (Map.class.isAssignableFrom(each)) {
			return this.collection("map", each, Map.class) + "<" + this.argument(arguments, 2, 0) + ", " + this.argument(arguments, 2, 1) + ">";
		}
		if (Collection.class.isAssignableFrom(each)) {
			return (Set.class.isAssignableFrom(each) ? this.collection("set", each, Set.class) : this.collection("list", each, List.class)) + "<" + this.argument(arguments, 1, 0) + ">";
		}
		for (Type argument : arguments) {
			this.type(argument);
		}
		if (!each.isPrimitive() && !this.isOfJava(each) && this.found.put(each.getName(), each) == null) {
			this.open.add(each);
		}
		return each.getName();
	}

	/** Its kind, and its class if it is another than usual: a caller cannot send every kind for it. */
	private String collection(String kind, Class<?> each, Class<?> usual) {
		return each == usual ? kind : kind + ":" + each.getName();
	}

	private String argument(Type[] arguments, int expected, int index) {
		return arguments.length == expected ? this.type(arguments[index]) : "?";
	}

	private boolean isOfJava(Class<?> each) {
		return each.getName().startsWith("java.") || each.getName().startsWith("javax.");
	}

	private void describe(Class<?> each) {
		List<String> lines = new ArrayList<String>();
		if (each.isEnum()) {
			lines.add("enum " + each.getName() + this.parents(each));
			for (Field field : each.getDeclaredFields()) {
				if (field.isEnumConstant()) {
					lines.add("  " + field.getName());
				}
			}
		} else {
			lines.add((each.isInterface() ? "interface " : Modifier.isAbstract(each.getModifiers()) ? "abstract " : "class ") + each.getName()
					+ this.parents(each));
			// As the Hessian serializer: the whole hierarchy, except static and transient. Two with the same name are both sent
			// Those of Throwable have their counterparts in a .NET exception. Another class of Java can have more, such as SQLException
			for (Class<?> level = each; level != null && level != Throwable.class; level = level.getSuperclass()) {
				for (Field field : level.getDeclaredFields()) {
					if (!Modifier.isStatic(field.getModifiers()) && !Modifier.isTransient(field.getModifiers())) {
						lines.add("  " + field.getName() + ": " + this.type(field.getGenericType()));
					}
				}
			}
		}
		Collections.sort(lines.subList(1, lines.size()));
		this.types.put(each.getName(), lines);
	}

	/** What it extends and implements. Of Java's own, only the exceptions: whoever declares one of these also declares this. */
	private String parents(Class<?> each) {
		Set<String> parents = new TreeSet<String>();
		if (each.getSuperclass() != null && !this.isOfJava(each.getSuperclass())) {
			parents.add(this.type(each.getSuperclass()));
		}
		for (Class<?> level = each.getSuperclass(); level != null && this.isOfJava(level) && Throwable.class.isAssignableFrom(level); level = level.getSuperclass()) {
			parents.add(level.getName());
		}
		for (Class<?> parent : each.getInterfaces()) {
			if (!this.isOfJava(parent)) {
				parents.add(this.type(parent));
			}
		}
		String separator = " extends ";
		StringBuilder text = new StringBuilder();
		for (String parent : parents) {
			text.append(separator).append(parent);
			separator = ", ";
		}
		return text.toString();
	}

	/** Remembers what a provider can send in the place of a class that was found. */
	private void subclasses(List<Class<?>> beside) {
		for (Class<?> each : beside) {
			for (Class<?> known : new ArrayList<Class<?>>(this.found.values())) {
				if (known != each && !known.isEnum() && known.isAssignableFrom(each) && !this.found.containsKey(each.getName()) && this.isComplete(each)) {
					this.type(each);
				}
			}
		}
	}

	/** Whether everything that its fields need is there. */
	private boolean isComplete(Class<?> each) {
		try {
			for (Class<?> level = each; level != null; level = level.getSuperclass()) {
				for (Field field : level.getDeclaredFields()) {
					field.getGenericType();
				}
			}
			return true;
		} catch (LinkageError failure) {
			this.skipped(each.getName(), failure);
		} catch (TypeNotPresentException failure) {
			this.skipped(each.getName(), failure);
		}
		return false;
	}

	/** Every class from the same places. */
	private List<Class<?>> beside(List<Class<?>> named) throws Exception {
		Set<File> places = new TreeSet<File>();
		for (Class<?> each : named) {
			if (each.getProtectionDomain().getCodeSource() != null) {
				places.add(new File(each.getProtectionDomain().getCodeSource().getLocation().toURI()));
			}
		}
		Set<String> names = new TreeSet<String>();
		for (File place : places) {
			if (place.isDirectory()) {
				this.names(place, "", names);
			} else {
				JarFile jar = new JarFile(place);
				try {
					for (JarEntry entry : Collections.list(jar.entries())) {
						this.name(entry.getName(), names);
					}
				} finally {
					jar.close();
				}
			}
		}
		List<Class<?>> classes = new ArrayList<Class<?>>();
		for (String name : names) {
			try {
				Class<?> each = this.load(name);
				// An anonymous class has no name that a contract could use
				if (!each.isAnonymousClass()) {
					classes.add(each);
				}
			} catch (ClassNotFoundException failure) {
				this.skipped(name, failure);
			} catch (LinkageError failure) {
				this.skipped(name, failure);
			}
		}
		return classes;
	}

	/** It needs something that is not there, so it cannot be a part of the contract. */
	private void skipped(String name, Throwable failure) {
		if (this.skipped.add(name)) {
			System.err.println("Skipped " + name + ": " + failure);
		}
	}

	private void names(File directory, String path, Set<String> names) throws IOException {
		File[] files = directory.listFiles();
		if (files == null) {
			throw new IOException("Cannot read " + directory);
		}
		for (File file : files) {
			if (file.isDirectory()) {
				this.names(file, path + file.getName() + "/", names);
			} else {
				this.name(path + file.getName(), names);
			}
		}
	}

	private void name(String path, Set<String> names) {
		if (path.endsWith(".class") && !path.startsWith("META-INF/") && !path.endsWith("module-info.class") && !path.endsWith("package-info.class")) {
			names.add(path.substring(0, path.length() - ".class".length()).replace('/', '.'));
		}
	}
}
