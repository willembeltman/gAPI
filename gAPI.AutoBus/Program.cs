using gAPI.AutoBus;
using gAPI.AutoBus.Helpers;
using gAPI.AutoBus.Models;
using gAPI.AutoSerializer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Linq;
using System.Text;

[Generator]
public class Program : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.CompilationProvider, (spc, compilation) =>
        {
//#if DEBUG
//            if (!Debugger.IsAttached)
//            {
//                Debugger.Launch(); // Triggert dialoog om te attachen
//            }
//#endif

            try
            {
                var allSymbols = compilation.GlobalNamespace.GetAllTypes().ToArray();

                var serviceContext = new ServiceContext(allSymbols);
                var serviceModelErrors = serviceContext.CheckForErrors();
                if (serviceModelErrors.Count > 0)
                {
                    var descriptor = new DiagnosticDescriptor("GAPIBUS001", "Invalid AutoBus contract", "{0}", "gAPI.AutoBus", DiagnosticSeverity.Error, true);
                    foreach (var error in serviceModelErrors)
                        spc.ReportDiagnostic(Diagnostic.Create(descriptor, Location.None, error));
                    return;
                }
                var sharedReferences = new SharedReferences(serviceContext, allSymbols);
                var customSpanSerializers = FindCustomSerializer.GetAllCustomSpanSerializers(allSymbols);
                var customComparers = FindCustomSerializer.GetAllCustomComparers(allSymbols);
                var customCreateCopys = FindCustomSerializer.GetAllCustomCreateCopys(allSymbols);
                var customMultipartFormDataContents = FindCustomSerializer.GetAllCustomMultipartFormDataContents(allSymbols);
                var generator = new Generator(serviceContext, sharedReferences, customSpanSerializers, customComparers, customCreateCopys, customMultipartFormDataContents);
                generator.Generate(spc);
            }
            catch (Exception ex)
            {
                ShowError(ex.ToString(), spc);
                //throw;
            }

        });
    }

    public void ShowError(Exception exception, SourceProductionContext CurrentSpc)
    {
        ShowError(exception.Message, CurrentSpc);
    }

    public void ShowError(string errorMessage, SourceProductionContext CurrentSpc)
    {
        //throw new Exception(errorMessage); // Helps while debugging
        var sourceCode = $"#error gAPI.AutoBus: {errorMessage.Replace("\r", "").Replace("\n", " ")}";
        CurrentSpc.AddSource("Gapi_Error.AutoBus.g.cs", SourceText.From(sourceCode, Encoding.UTF8));
    }
}