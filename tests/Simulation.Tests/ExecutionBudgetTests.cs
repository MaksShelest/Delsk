using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class ExecutionBudgetTests
{
    [Theory]
    [InlineData(2,1,false,1)]
    [InlineData(8,16,true,1)]
    [InlineData(1,16,false,1)]
    [InlineData(100,16,false,2)]
    public void BudgetIncludesTheWriter(int request,int available,bool mobile,int expected)
        => Assert.Equal(expected,ExecutionBudget.Resolve(request,available,mobile));
}
