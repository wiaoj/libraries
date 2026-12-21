using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Fixture.Fail.ProductionFriend")]

namespace Fixture.Fail.Internal;

// A public type in an Internal namespace is exported.
public class Leaked {
    // A nested public type under a public outer type is exported too.
    public class Nested { }
}

// A public type nested in an internal type is not exported.
internal class Hidden {
    public class Nested { }
}

namespace Fixture.Fail.Internal.Block {
    // A block-scoped namespace must not reset the exported chain.
    public class BlockLeaked { }
}
