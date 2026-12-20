# Shared by Build-CorrectnessPackageConsumer.ps1 and Verify-CorrectnessPackage.ps1, which both restore the
# verifier against one candidate package.

function Write-CandidateNuGetConfig {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Feed
    )
    # A NuGet config preserves URL sources on Windows; repeated --source arguments can
    # normalize the HTTPS source as a filesystem path in the restore invocation.
    $config = [System.Xml.XmlWriter]::Create($Path)
    try {
        $config.WriteStartElement('configuration')
        $config.WriteStartElement('packageSources')
        $config.WriteElementString('clear', '')
        foreach ($source in @(@('candidate', $Feed), @('nuget.org', 'https://api.nuget.org/v3/index.json'))) {
            $config.WriteStartElement('add')
            $config.WriteAttributeString('key', $source[0])
            $config.WriteAttributeString('value', $source[1])
            $config.WriteEndElement()
        }
        $config.WriteEndElement()
        # Source mapping: the package under test can only come from the candidate folder, every other ID only from nuget.org.
        $config.WriteStartElement('packageSourceMapping')
        foreach ($map in @(@('candidate', 'OoplesFinance.StockIndicators'), @('nuget.org', '*'))) {
            $config.WriteStartElement('packageSource')
            $config.WriteAttributeString('key', $map[0])
            $config.WriteStartElement('package')
            $config.WriteAttributeString('pattern', $map[1])
            $config.WriteEndElement()
            $config.WriteEndElement()
        }
        $config.WriteEndElement()
        $config.WriteEndElement()
    } finally { $config.Dispose() }
}
