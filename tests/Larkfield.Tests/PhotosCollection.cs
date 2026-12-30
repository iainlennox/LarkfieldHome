namespace Larkfield.Tests;

// Every test application writes its photographs to one shared folder inside the web project's directory, and each
// application start clears that folder wherever the database is deleted and refilled (Q2). Two applications running at
// once — even from different test classes — would therefore delete each other's photographs from disk. So every class
// that uses a TestApp joins this collection, and the whole suite runs its test classes one at a time.
[CollectionDefinition("Photos")]
public sealed class PhotosCollection { }