-- The state machines that several hosts run: where each one is in memory, and its delayed events.
-- These tables hold the current state, not records: the runtime role changes them.

-- When a host was heard last. One that is silent for too long is lost: others may claim its trees.
create table host (
	-- Empty, here and below: the application names no tenant.
	tenant_id  text        not null check (char_length(tenant_id) <= 128),
	name       text        not null check (char_length(name) between 1 and 128),
	-- Where it takes events: the other hosts learn them when a state machine is in this one.
	addresses  text[]      not null,
	heard_at   timestamptz not null,
	primary key (tenant_id, name)
);

-- A root state machine with all it invoked: it is in one host, or suspended.
create table tree (
	tenant_id     text        not null check (char_length(tenant_id) <= 128),
	root_id       text        not null check (char_length(root_id) between 1 and 512),
	-- The claim that made the tree known: only that one, repeated or not, is told that the tree was not known before.
	added_by      uuid        not null,
	-- The host that claimed the tree last and did not give it up; null: the tree is suspended.
	owner         text,
	-- The lost host the tree was claimed from: it has it again when the claiming one cannot resume it.
	lost_owner    text,
	-- The tree left the memory before it finished its work: a host resumes it without an event.
	unfinished    boolean     not null,
	-- The host that was told to resume the tree and did not claim it yet.
	offered_to    text,
	claimed_at    timestamptz,
	-- How many times in a row the tree left its host unfinished soon after the claim, and until when it is not offered for that.
	quick_ends    int         not null,
	resume_after  timestamptz,
	primary key (tenant_id, root_id)
);

create index tree_by_owner on tree (tenant_id, owner);
create index tree_unfinished on tree (tenant_id) where owner is null and unfinished;
create index tree_by_offer on tree (tenant_id, offered_to) where offered_to is not null;

-- The state machines of a tree, the root among them.
create table machine (
	tenant_id   text not null,
	session_id  text not null check (char_length(session_id) between 1 and 512),
	root_id     text not null,
	primary key (tenant_id, session_id),
	foreign key (tenant_id, root_id) references tree (tenant_id, root_id) on delete cascade
);

create index machine_by_tree on machine (tenant_id, root_id);

-- The hosts that could not resume a tree since it was suspended.
create table failed_resume (
	tenant_id  text        not null,
	root_id    text        not null,
	host       text        not null,
	failed_at  timestamptz not null,
	primary key (tenant_id, root_id, host),
	foreign key (tenant_id, root_id) references tree (tenant_id, root_id) on delete cascade
);

-- The delayed events that were handed over and are not completed. The content is the host's: the server does not read it.
create table delayed_event (
	tenant_id   text        not null,
	id          uuid        not null,
	session_id  text        not null,
	send_id     text        check (char_length(send_id) between 1 and 512),
	fire_on     timestamptz not null,
	data        bytea       not null,
	-- The host that has the event to send.
	given_to    text,
	primary key (tenant_id, id),
	foreign key (tenant_id, session_id) references machine (tenant_id, session_id) on delete cascade
);

create index delayed_event_by_time on delayed_event (tenant_id, fire_on);
create index delayed_event_by_host on delayed_event (tenant_id, given_to) where given_to is not null;
create index delayed_event_by_machine on delayed_event (tenant_id, session_id, send_id);
