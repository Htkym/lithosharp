using LithoSharp.Tests;

return args is [GeneratedSiteInspectorTests.InspectionChildCommand, var root]
    ? await GeneratedSiteInspectorTests.RunInspectionChildAsync(root)
    : await MicrosoftTestingPlatformApplication.RunAsync(args);
