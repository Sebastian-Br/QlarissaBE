using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Qlarissa.WebAPI.Tests;

/// <summary>A host environment whose content root is a test directory.</summary>
internal sealed class FakeHostEnvironment(string contentRootPath) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "t";
    public string ContentRootPath { get; set; } = contentRootPath;
    public IFileProvider ContentRootFileProvider { get; set; } = null!;
}
