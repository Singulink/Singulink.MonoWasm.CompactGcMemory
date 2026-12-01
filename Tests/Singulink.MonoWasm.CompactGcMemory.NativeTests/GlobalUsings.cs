global using Microsoft.VisualStudio.TestTools.UnitTesting;
global using Shouldly;

// Every test compiles and runs its own programs in its own folder.
[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]
