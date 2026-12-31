## What changes and why

`Engine.txt` records the first byte of compressed content. The state of a run and the payload of a recorded value are compressed
from 2 KiB on, in the columns they already had. A document that a run received stands several times in its state, and PostgreSQL
spent most of a commit on compressing those copies itself.

## What happens to stored data

Smaller content is stored as the text it is, and so is all content that earlier builds stored: text never starts with that byte, so
this build reads it. An earlier build can't read a compressed state. `CompressedContentTests` pins a stored value, so that later
builds keep reading it.
