package com.kepler.com.caucho.hessian.io;

/**
 * Kepler addition: StackTraceElementDeserializer without reflective access, for JDK 16+
 */
public class UnsafeStackTraceElementDeserializer extends UnsafeDeserializer {
  public UnsafeStackTraceElementDeserializer()
  {
    super(StackTraceElement.class);
  }

  @Override
  protected Object instantiate()
    throws Exception
  {
    // Not allocateInstance: a field missing from the wire keeps a non-null default
    return new StackTraceElement("", "", "", 0);
  }
}
