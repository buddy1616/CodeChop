using CODE.Compiler;

try
{
    if (args is ["new", _] or ["new", _, "--freeball"])
        Console.WriteLine(Project.Create(Path.ChangeExtension(args[1], ".codeproj"), args.Length == 3));
    else if (args.Length == 2 && args[0] is "build" or "rebuild" or "clean" or "run")
    {
        var exe = await Project.Build(args[1], args[0]);
        if (args[0] == "run")
        {
            var result = await Processes.Run(Path.GetDirectoryName(exe)!, exe);
            Console.Write(result.Output);
            return result.Exit;
        }
        Console.WriteLine(exe);
    }
    else throw new ArgumentException("codec new path/name.codeproj [--freeball] | build|rebuild|clean|run file");
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
