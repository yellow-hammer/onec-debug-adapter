using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Newtonsoft.Json;
using Onec.DebugAdapter.Services;
using Xunit;

namespace Onec.DebugAdapter.Tests
{
    public class VariableRangeTests
    {
        [Theory]
        [InlineData(null, null, 0, 3)]
        [InlineData(null, 1, 0, 1)]
        [InlineData(1, 1, 1, 2)]
        [InlineData(1, 0, 1, 3)]
        [InlineData(2, null, 2, 3)]
        [InlineData(2, int.MaxValue, 2, 3)]
        [InlineData(4, 1, 3, 3)]
        public void ДиапазонСохраняетИндексыИСсылкиМассива(int? start, int? count, int from, int to)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "dap", "array.json");
            var response = JsonConvert.DeserializeObject<VariablesResponse>(File.ReadAllText(path))!;
            var original = response.Variables.Select(v => (v.Name, v.Value, v.VariablesReference)).ToArray();

            V8DebugAdapter.ApplyVariableRange(response, new VariablesArguments { Start = start, Count = count });

            Assert.Equal(original[from..to], response.Variables.Select(v => (v.Name, v.Value, v.VariablesReference)));
        }
    }
}
