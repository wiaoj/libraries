using WidgetAlias = Fixture.Contracts.IWidget;

namespace Fixture.Contracts {
    public static class GoodExtensions {
        public static void ByAlias(this WidgetAlias widget) { }
        public static void ByGlobal(this global::Fixture.Contracts.IUnique value) { }
        public static void ByRef(this ref IUnique value) { }
    }
}

namespace Fixture.Other {
    public static class WrongExtensions {
        public static void ByQualified(this Fixture.Contracts.IWidget widget) { }
        extension(Fixture.Contracts.IUnique value) {
            public int Length => 0;
        }
    }
}
