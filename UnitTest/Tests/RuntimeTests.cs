using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace UnitTest
{
    internal static class RuntimeTests
    {
        public static void Reflection(TestContext ctx)
        {
            Type probe = typeof(ReflectionProbe);
            ctx.Equal("probe.name", "ReflectionProbe", probe.Name);
            ctx.True("probe.addByName", probe.GetMethod("Add", BindingFlags.Public | BindingFlags.Static) != null);
            ctx.True("probe.markerByName", probe.GetField("Marker", BindingFlags.Public | BindingFlags.Static) != null);
            ctx.True("probe.propertyByName", probe.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance) != null);

            MethodInfo add = null;
            foreach (MethodInfo method in probe.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (method.ReturnType == typeof(int) && parameters.Length == 2 &&
                    parameters[0].ParameterType == typeof(int) && parameters[1].ParameterType == typeof(int))
                {
                    add = method;
                    break;
                }
            }
            ctx.True("probe.addFound", add != null);
            if (add != null)
                ctx.Equal("probe.add", 9, add.Invoke(null, new object[] { 4, 5 }));

            FieldInfo marker = null;
            foreach (FieldInfo field in probe.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.FieldType == typeof(string))
                {
                    marker = field;
                    break;
                }
            }
            ctx.True("probe.markerFound", marker != null);
            if (marker != null)
                ctx.Value("probe.marker", marker.GetValue(null));

            object instance = Activator.CreateInstance(typeof(ReflectionProbe), new object[] { 3 });
            PropertyInfo property = null;
            foreach (PropertyInfo candidate in probe.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (candidate.PropertyType == typeof(int))
                {
                    property = candidate;
                    break;
                }
            }
            ctx.True("probe.propertyFound", property != null);
            if (property != null)
                ctx.Value("probe.value", property.GetValue(instance, null));

            ctx.True("reflect.listGeneric", typeof(List<>).IsGenericTypeDefinition);
            ctx.Equal("reflect.genericArgs", 2, typeof(Dictionary<,>).GetGenericArguments().Length);
            ctx.Equal("reflect.listArgs", 1, typeof(List<>).GetGenericArguments().Length);
            ctx.True("reflect.valuetype", typeof(int).IsValueType);
            ctx.False("reflect.interface", typeof(int).IsInterface);

            MethodInfo toString = typeof(int).GetMethod("ToString", Type.EmptyTypes);
            ctx.True("reflect.systemMethod", toString != null);
            if (toString != null)
                ctx.Equal("reflect.invoke", "123", toString.Invoke(123, null));

            Type boxType = typeof(Box<int>);
            object created = Activator.CreateInstance(boxType, new object[] { 77 });
            ctx.Value("activator.box", ((Box<int>)created).Value);

            Array colors = Enum.GetValues(typeof(Color));
            ctx.Equal("reflect.enumCount", 3, colors.Length);
            ctx.True("reflect.enumUnderlying", Enum.GetUnderlyingType(typeof(Color)) == typeof(int));
            ctx.True("reflect.enumIsDefined", Enum.IsDefined(typeof(Color), Color.Green));

            Assembly assembly = Assembly.GetExecutingAssembly();
            ctx.Equal("assembly.name", "UnitTest", assembly.GetName().Name);
            ctx.True("assembly.entryPoint", assembly.EntryPoint != null);
            ctx.True("assembly.containsProbe", assembly.GetType("UnitTest.ReflectionProbe") != null);
        }

        public static void Resources(TestContext ctx)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            const string resourceName = "UnitTest.StressResource.txt";

            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                ctx.True("resource.found", stream != null);
                if (stream != null)
                {
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string content = reader.ReadToEnd();
                        ctx.Value("resource.length", content.Length);
                        ctx.Value("resource.content", content);
                        ctx.True("resource.notEmpty", content.Length > 0);
                    }
                }
            }

            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                ctx.True("resource.foundAgain", stream != null);
            }
        }
    }
}
