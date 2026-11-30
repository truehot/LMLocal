using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace LMLocal.Tests.Architecture
{
    /// <summary>Collects every type a type definition (with its nested and compiler-generated types) refers to in IL.</summary>
    internal static class TypeReferenceCollector
    {
        /// <summary>Full names of referenced types, nested types folded into their top-level type.</summary>
        public static HashSet<string> Collect(TypeDefinition type)
        {
            var refs = new HashSet<TypeReference>();
            CollectType(type, refs);

            var names = new HashSet<string>();
            foreach (var r in refs)
                names.Add(TopLevelFullName(r));
            return names;
        }

        private static string TopLevelFullName(TypeReference type)
        {
            while (type.DeclaringType != null)
                type = type.DeclaringType;
            return type.Namespace + "." + type.Name;
        }

        private static void CollectType(TypeDefinition t, HashSet<TypeReference> into)
        {
            Add(t.BaseType, into);
            AddAttributes(t, into);
            foreach (var i in t.Interfaces)
                Add(i.InterfaceType, into);
            AddConstraints(t, into);

            foreach (var f in t.Fields)
            {
                Add(f.FieldType, into);
                AddAttributes(f, into);
            }

            foreach (var p in t.Properties)
            {
                Add(p.PropertyType, into);
                AddAttributes(p, into);
            }

            foreach (var e in t.Events)
                Add(e.EventType, into);

            foreach (var m in t.Methods)
                CollectMethod(m, into);

            foreach (var n in t.NestedTypes)
                CollectType(n, into);
        }

        private static void CollectMethod(MethodDefinition m, HashSet<TypeReference> into)
        {
            AddAttributes(m, into);
            Add(m.ReturnType, into);
            foreach (var p in m.Parameters)
            {
                Add(p.ParameterType, into);
                AddAttributes(p, into);
            }
            AddConstraints(m, into);

            if (!m.HasBody)
                return;

            foreach (var v in m.Body.Variables)
                Add(v.VariableType, into);

            foreach (var h in m.Body.ExceptionHandlers)
                Add(h.CatchType, into);

            foreach (var ins in m.Body.Instructions)
            {
                var typeRef = ins.Operand as TypeReference;
                if (typeRef != null)
                {
                    Add(typeRef, into);
                    continue;
                }

                var methodRef = ins.Operand as MethodReference;
                if (methodRef != null)
                {
                    AddMethodReference(methodRef, into);
                    continue;
                }

                var fieldRef = ins.Operand as FieldReference;
                if (fieldRef != null)
                {
                    Add(fieldRef.DeclaringType, into);
                    Add(fieldRef.FieldType, into);
                }
            }
        }

        private static void AddMethodReference(MethodReference m, HashSet<TypeReference> into)
        {
            Add(m.DeclaringType, into);
            Add(m.ReturnType, into);
            foreach (var p in m.Parameters)
                Add(p.ParameterType, into);

            var generic = m as GenericInstanceMethod;
            if (generic != null)
            {
                foreach (var a in generic.GenericArguments)
                    Add(a, into);
            }
        }

        private static void AddConstraints(IGenericParameterProvider provider, HashSet<TypeReference> into)
        {
            foreach (var gp in provider.GenericParameters)
            {
                foreach (var c in gp.Constraints)
                    Add(c.ConstraintType, into);
            }
        }

        /// <summary>Attribute types only: reading constructor arguments would resolve foreign assemblies.</summary>
        private static void AddAttributes(ICustomAttributeProvider provider, HashSet<TypeReference> into)
        {
            if (!provider.HasCustomAttributes)
                return;

            foreach (var a in provider.CustomAttributes)
                Add(a.AttributeType, into);
        }

        /// <summary>Adds the element type of arrays, by-refs and generic instances, and every generic argument.</summary>
        private static void Add(TypeReference type, HashSet<TypeReference> into)
        {
            while (type != null)
            {
                var genericInstance = type as GenericInstanceType;
                if (genericInstance != null)
                {
                    foreach (var a in genericInstance.GenericArguments)
                        Add(a, into);
                    type = genericInstance.ElementType;
                    continue;
                }

                var spec = type as TypeSpecification;
                if (spec != null)
                {
                    type = spec.ElementType;
                    continue;
                }

                if (!(type is GenericParameter))
                    into.Add(type);
                return;
            }
        }
    }
}
