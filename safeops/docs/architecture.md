# SafeOps Architecture

SafeOps is planned as a native Windows utility with a minimal Explorer command bridge and a managed transaction engine. The shell extension must only collect Explorer selections, write a manifest, signal or launch SafeOps, and return quickly.

The transaction engine is the source of truth for exact undo. Native Explorer undo is not inspected or inferred.
