-- Agenvory AI — initial core schema.
--
-- This is a starting schema, not the final production migration. Before a
-- multi-tenant launch we add composite tenant-scoped constraints, authorization
-- checks, indexes, data retention and migration tests.
--
-- Passwords are stored only as secure hashes through a real authentication system.
-- API keys must never be stored in these tables as plaintext.
--
-- From Milestone 5 onward, EF Core migrations are the source of truth. This file
-- documents the intended shape and is useful for review and for bootstrapping a
-- scratch database by hand.

CREATE EXTENSION IF NOT EXISTS pgcrypto;

CREATE TABLE organizations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(200) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE users (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    email VARCHAR(255) NOT NULL UNIQUE,
    full_name VARCHAR(200),
    password_hash TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE organization_members (
    organization_id UUID REFERENCES organizations(id),
    user_id UUID REFERENCES users(id),
    role VARCHAR(50) NOT NULL DEFAULT 'Member',
    PRIMARY KEY (organization_id, user_id)
);

CREATE TABLE agents (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL,
    role VARCHAR(100) NOT NULL,
    description TEXT,
    system_prompt TEXT NOT NULL,
    model VARCHAR(150) NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE conversations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    organization_id UUID REFERENCES organizations(id),
    user_id UUID REFERENCES users(id),
    title VARCHAR(300),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE messages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    conversation_id UUID NOT NULL REFERENCES conversations(id),
    role VARCHAR(50) NOT NULL,
    content TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE agent_runs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    organization_id UUID NOT NULL REFERENCES organizations(id),
    conversation_id UUID REFERENCES conversations(id),
    user_id UUID REFERENCES users(id),
    user_input TEXT NOT NULL,
    final_output TEXT,
    status VARCHAR(50) NOT NULL DEFAULT 'Pending',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    completed_at TIMESTAMPTZ
);

CREATE TABLE agent_executions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    agent_run_id UUID NOT NULL REFERENCES agent_runs(id),
    agent_id UUID NOT NULL REFERENCES agents(id),
    input TEXT,
    output TEXT,
    status VARCHAR(50) NOT NULL DEFAULT 'Pending',
    execution_order INT NOT NULL DEFAULT 0,
    started_at TIMESTAMPTZ,
    completed_at TIMESTAMPTZ
);

CREATE TABLE tools (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL UNIQUE,
    description TEXT,
    input_schema JSONB NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE agent_tools (
    agent_id UUID REFERENCES agents(id),
    tool_id UUID REFERENCES tools(id),
    PRIMARY KEY (agent_id, tool_id)
);

CREATE TABLE tool_executions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    agent_execution_id UUID NOT NULL REFERENCES agent_executions(id),
    tool_name VARCHAR(100) NOT NULL,
    input_json JSONB,
    output_json JSONB,
    status VARCHAR(50) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE memories (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    organization_id UUID NOT NULL REFERENCES organizations(id),
    content TEXT NOT NULL,
    category VARCHAR(100),
    metadata JSONB,
    -- Provenance. A memory is injected into future prompts, so an operator-curated
    -- fact and something a model inferred while reading a web page must be tellable
    -- apart afterwards: 'Operator', 'Agent' or 'System'.
    source VARCHAR(50) NOT NULL,
    created_by_run_id UUID,
    -- Applied when reading rather than by deleting the row, so an expired memory stays
    -- auditable: you can still see what an agent was told last month.
    expires_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    -- Stored and generated, so PostgreSQL recomputes it on every write and it cannot
    -- drift out of step with the row. Content outweighs category: a memory filed under
    -- "pricing" is a weaker match for "pricing" than one that discusses it.
    search_vector TSVECTOR GENERATED ALWAYS AS (
        setweight(to_tsvector('english', coalesce(content, '')), 'A') ||
        setweight(to_tsvector('english', coalesce(category, '')), 'B')
    ) STORED
);

CREATE INDEX ix_memories_organization_id_category ON memories (organization_id, category);
CREATE INDEX ix_memories_organization_id_expires_at ON memories (organization_id, expires_at);
CREATE INDEX ix_memories_created_by_run_id ON memories (created_by_run_id);
CREATE INDEX ix_memories_search_vector ON memories USING GIN (search_vector);

CREATE TABLE usage_records (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    agent_run_id UUID NOT NULL REFERENCES agent_runs(id),
    agent_id UUID REFERENCES agents(id),
    model VARCHAR(150),
    input_tokens INT DEFAULT 0,
    output_tokens INT DEFAULT 0,
    estimated_cost NUMERIC(18,8) DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE approvals (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    agent_run_id UUID NOT NULL REFERENCES agent_runs(id),
    action_description TEXT NOT NULL,
    status VARCHAR(50) NOT NULL DEFAULT 'Pending',
    approved_by UUID REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Not yet defined: workflows, workflow_steps. They arrive with the workflow
-- module so their shape follows the orchestrator's real task-plan model rather
-- than a guess made up front.

-- Sessions. An access token cannot be revoked, so this is the row that can be:
-- deleting it ends a session and nothing else does. Only a hash is stored, and it is a
-- plain SHA-256 rather than a password algorithm because the token is 256 random bits,
-- so there is no dictionary to slow an attacker down through.
CREATE TABLE refresh_tokens (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    -- Groups one login's rotation chain, so reuse detection can revoke all of it.
    session_id UUID NOT NULL,
    user_id UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    organization_id UUID NOT NULL,
    token_hash VARCHAR(128) NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    revoked_at TIMESTAMPTZ,
    revoked_reason VARCHAR(200)
);

-- Unique: two rows sharing a hash would be two live credentials that revoking one
-- does not stop.
CREATE UNIQUE INDEX ix_refresh_tokens_token_hash ON refresh_tokens (token_hash);
CREATE INDEX ix_refresh_tokens_session_id ON refresh_tokens (session_id);
CREATE INDEX ix_refresh_tokens_user_id ON refresh_tokens (user_id);
