namespace Simulation.Hosting;

// Основной поток уже входит в лимит. Параллельная проверка не создаёт вложенных задач.
public static class ExecutionBudget
{
    public static int Workers(int requested) => Resolve(requested, Environment.ProcessorCount, OperatingSystem.IsAndroid());

    public static int Resolve(int requested, int available, bool mobile) =>
        mobile || available < 2 || requested < 2 ? 1 : available >= 4 && requested >= 4 ? 4 : 2;
}
