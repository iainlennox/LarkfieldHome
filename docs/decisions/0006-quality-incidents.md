# 6. Workers report damaged stock, and the model only drafts the description

Every rule about damage reports and quality incidents is in `QualityIncidentService`, as the transfer rules are in `TransferService`. Only warehouse staff can report, always for the warehouse they're signed in to. Managers can close an incident, and nobody can edit one.

An unfinished report is kept in memory and isn't in the incidents table, so it can't be mistaken for an incident. The page also saves what's been typed in the background, because a phone can easily lose the page. An incident takes its report's Id, so pressing "Submit incident" twice files it once.

The model is limited to drafting:

- It gets the photographs and nothing else, and has no tools. It's told not to describe people, and to treat writing in a photograph as part of the picture.
- Its text goes into the description box for the worker to check. A newer draft can replace an untouched draft, but never the worker's own words.
- If there's no model, or it fails or takes longer than a minute, the worker writes the description. A draft is dropped if the photographs change while it's being written.

Photographs are files in a folder beside the database, `App_Data/larkfield-photos` by default, and are deleted with it at every start. Their names are made up by the application. A photograph is accepted if its name ends in .jpg, .jpeg or .png and its content starts as a JPEG or PNG does. The rest of the file isn't checked.

An incident that belongs to another warehouse gets the same "not found" reply as one that doesn't exist.
