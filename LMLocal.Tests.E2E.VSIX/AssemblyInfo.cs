using Microsoft.VisualStudio.TestTools.UnitTesting;

// E2E tests share one experimental VS instance, a fixed named pipe and LM Studio, so the assembly must never run tests in parallel.
[assembly: DoNotParallelize]
