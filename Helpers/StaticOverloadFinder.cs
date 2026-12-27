using System.Reflection;

namespace LargeScreenClockRevived.Helpers;

public static class StaticOverloadFinder
{

    public static MethodInfo? Find(Type? type, string name, int arity, Type returnType, Type argumentType)
    {
        if (type is null) return null;

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (method.Name != name) continue;
            if (method.ReturnType != returnType) continue;

            var parameters = method.GetParameters();
            if (parameters.Length != arity) continue;

            var fits = true;
            foreach (var p in parameters)
            {
                if (p.ParameterType == argumentType) continue;

                var underlying = Nullable.GetUnderlyingType(p.ParameterType);
                if (underlying == argumentType || p.ParameterType == typeof(object)) continue;

                fits = false;
                break;
            }

            if (fits) return method;
        }

        return null;
    }
}
