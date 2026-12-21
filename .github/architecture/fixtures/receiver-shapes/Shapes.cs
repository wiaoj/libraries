namespace Fixture.Shapes;

public interface IWidget;

public static class ShapeExtensions {
    public static void Array(this IWidget[] widgets) { }
    public static unsafe void Pointer(this IWidget* widget) { }
    public static void Tuple(this (int A, int B) value) { }
    public static void Nullable(this IWidget? widget) { }
}
