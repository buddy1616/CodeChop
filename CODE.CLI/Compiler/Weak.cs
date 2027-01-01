namespace CODE.Compiler;

record WeakOperation(Value Source, CodeType Result) : Value(Result);

public sealed partial class Compilation
{
    internal bool IsWeak(ClassDef cls) => origins.GetValueOrDefault(cls) == "Memory.Weak" && IsLibrary(cls.Initialize);
}

sealed partial class LLVM
{
    // The root owns one implicit weak reference until all fields have been
    // destroyed. A weak handle pins the allocation (including view offsets),
    // never the fields. Only a successful nonzero CAS can acquire ownership.
    void EmitObjectLifetime() => code.AppendLine("""
        define internal void @weak.add(ptr %root) {
          %nil = icmp eq ptr %root, null
          br i1 %nil, label %done, label %add
        add:
          %cell = getelementptr i8, ptr %root, i64 -16
          %old = atomicrmw add ptr %cell, i64 1 monotonic
          br label %done
        done:
          ret void
        }
        define internal void @weak.drop(ptr %root) {
          %nil = icmp eq ptr %root, null
          br i1 %nil, label %done, label %dec
        dec:
          %cell = getelementptr i8, ptr %root, i64 -16
          %old = atomicrmw sub ptr %cell, i64 1 acq_rel
          %last = icmp eq i64 %old, 1
          br i1 %last, label %dispose, label %done
        dispose:
          %allocation = getelementptr i8, ptr %root, i64 -24
          call void @free(ptr %allocation)
          br label %done
        done:
          ret void
        }
        define internal ptr @weak.lock(ptr %view) {
          %nil = icmp eq ptr %view, null
          br i1 %nil, label %expired, label %start
        start:
          %root = load ptr, ptr %view
          %cell = getelementptr i8, ptr %root, i64 -8
          br label %retry
        retry:
          %count = load atomic i64, ptr %cell acquire, align 8
          %dead = icmp eq i64 %count, 0
          br i1 %dead, label %expired, label %attempt
        attempt:
          %next = add i64 %count, 1
          %pair = cmpxchg ptr %cell, i64 %count, i64 %next acq_rel acquire
          %ok = extractvalue {i64,i1} %pair, 1
          br i1 %ok, label %locked, label %retry
        locked:
          ret ptr %view
        expired:
          ret ptr null
        }
        define internal void @object.enqueue(ptr %root, ptr %queue) {
          %nil = icmp eq ptr %root, null
          br i1 %nil, label %done, label %dec
        dec:
          %cell = getelementptr i8, ptr %root, i64 -8
          %old = atomicrmw sub ptr %cell, i64 1 acq_rel
          %last = icmp eq i64 %old, 1
          br i1 %last, label %push, label %done
        push:
          %link = getelementptr i8, ptr %root, i64 -24
          %head = load ptr, ptr %queue
          store ptr %head, ptr %link
          store ptr %root, ptr %queue
          br label %done
        done:
          ret void
        }
        define internal void @drop.object(ptr %root) {
          %nil = icmp eq ptr %root, null
          br i1 %nil, label %done, label %dec
        dec:
          %cell = getelementptr i8, ptr %root, i64 -8
          %old = atomicrmw sub ptr %cell, i64 1 acq_rel
          %last = icmp eq i64 %old, 1
          br i1 %last, label %drain, label %done
        drain:
          call void @object.drain(ptr %root)
          br label %done
        done:
          ret void
        }
        define internal void @object.drain(ptr %root) {
        entry:
          %queue = alloca ptr
          store ptr null, ptr %queue
          br label %destroy
        pop:
          %link = getelementptr i8, ptr %head, i64 -24
          %next = load ptr, ptr %link
          store ptr %next, ptr %queue
          br label %destroy
        destroy:
          %p = phi ptr [%root, %entry], [%head, %pop]
          %slot = getelementptr ptr, ptr %p, i64 1
          %table = load ptr, ptr %slot
          %destroyer = load ptr, ptr %table
          call void %destroyer(ptr %p, ptr %queue)
          call void @weak.drop(ptr %p)
          %head = load ptr, ptr %queue
          %empty = icmp eq ptr %head, null
          br i1 %empty, label %done, label %pop
        done:
          ret void
        }
        """);
}
