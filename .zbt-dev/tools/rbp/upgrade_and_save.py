import clr

clr.AddReference("RevitAPI")
from Autodesk.Revit.DB import SaveOptions

import revit_script_util
from revit_script_util import Output


doc = revit_script_util.GetScriptDocument()
source_path = revit_script_util.GetRevitFilePath()

Output("RBP_UPGRADE_TEST_BEGIN")
Output("Source path: " + source_path)
Output("Document title: " + doc.Title)
Output("Revit version: " + doc.Application.VersionName)
Output("Is read-only before save: " + str(doc.IsReadOnly))
Output("Is modified before save: " + str(doc.IsModified))

if doc.IsReadOnly:
    raise Exception("Test document is read-only; refusing to save.")

save_options = SaveOptions()
save_options.Compact = False
doc.Save(save_options)

Output("Document.Save completed.")
Output("Is modified after save: " + str(doc.IsModified))
Output("RBP_UPGRADE_TEST_SUCCESS")
