using Xunit;

// OCCT native work is serialized by the recognizer's gate; the test host must not run
// test classes in parallel against the single-threaded native kernel either.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
